using System.Globalization;
using System.Runtime.CompilerServices;
using DotCL;
using T80.Acoustics;
using static DotCL.DotclHost;

namespace T80.Lisp;

internal static class Mist
{
    internal static void Install(Func<CancellationToken> cancellation)
    {
        // Only the small descriptor crosses into Lisp. When its last reference
        // is gone, the kernel bank can be collected with it.
        var recordings=new ConditionalWeakTable<LispVector,StudioRecording>();
        StudioRecording Lookup(object? handle) =>
            handle is LispVector v && recordings.TryGetValue(v,out var result) ? result :
                throw new ArgumentException("Expected a compiled MIST scene in this Lisp image.");

        Register("%mist-numbers", a=>string.Join(" ",Numerics.Samples(a[0])
            .Select(x=>x.ToString("R",CultureInfo.InvariantCulture))));
        Register("%mist-rate", a=>StudioAudio.Clock((string)a[0]!));
        Register("%mist-estimate", a=>
        {
            if (a is not [string program,var rate,string directory,var budget])
                throw new ArgumentException("Expected a MIST scene, clock, cache directory and time budget in ms.");
            var probe=StudioEstimate.Run(StudioScene.Read(program,ViSearch.Index(rate)),
                directory.Length==0?null:directory,ViSearch.Index(budget),cancellation());
            static LispObject Optional(double? x) => x.HasValue ? new DoubleFloat(x.Value) : Nil.Instance;
            return new LispVector([new LispString(probe.Engine),new LispString(probe.Status),
                new DoubleFloat(probe.ElapsedMs),Optional(probe.SearchMs),
                Fixnum.Make(probe.Completed),Fixnum.Make(probe.Total),
                Optional(probe.RelativeError),new LispString(probe.Detail)]);
        });
        Register("%mist-compile", a=>
        {
            if (a is not [string program,var rate,string directory])
                throw new ArgumentException("Expected a MIST scene, clock and cache directory.");
            var ir=new StudioRecording(StudioScene.Read(program,ViSearch.Index(rate)),
                directory.Length==0?null:directory,cancellation());
            var descriptor=new LispVector([new LispString(ir.Key),Fixnum.Make(ir.Rate),
                Fixnum.Make(ir.Frames),Fixnum.Make(ir.Impulses.Length), Fixnum.Make(ir.Reused?1:0)]);
            recordings.Add(descriptor,ir);
            return descriptor;
        });
        Register("%mist-response", a=>
        {
            var ir=Lookup(a[0]);
            int index=ViSearch.Index(a[1]);
            if (index>=ir.Impulses.Length || a[2] is not ("L" or "R"))
                throw new ArgumentException("Expected a source index and capsule L or R.");
            var pair=ir.Impulses[index];
            return Numerics.Vector((string)a[2]! == "L" ? pair.Left : pair.Right);
        });
        Register("%mist-sweep", a=>
        {
            if (a is not [var descriptor,string destination,var low])
                throw new ArgumentException("Expected a compiled MIST scene, output WAV and start frequency.");
            int startHz=ViSearch.Index(low);
            var ir=Lookup(descriptor);
            if (!destination.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) || File.Exists(destination))
                throw new IOException("Choose a new .wav file: "+destination);
            var token=cancellation();
            token.ThrowIfCancellationRequested();
            var signal=Audio.SweepSignal.Create(ir.Rate,out _,startHz);
            int lead=(int)Math.Round(.6*ir.Rate), tail=(int)Math.Round(1.1*ir.Rate);
            var drive=new double[lead+signal.Length];
            for(int i=0;i<signal.Length;i++) drive[lead+i]=signal[i];

            // The common drive allows summing signed kernels before convolution.
            // Each already contains its own flight times, delays and wall filters.
            var sum=new StudioTake(new double[ir.Frames],new double[ir.Frames]);
            foreach(var pair in ir.Impulses)
                for(int i=0;i<ir.Frames;i++)
                {
                    sum.Left[i]+=pair.Left[i];
                    sum.Right[i]+=pair.Right[i];
                }
            int frames=drive.Length+ir.Frames-1+tail;
            var take=new StudioTransfer([sum]).Render([drive],frames,token);
            token.ThrowIfCancellationRequested();
            StudioAudio.Save(destination,ir.Rate,take.Left,take.Right,startHz);
            return new LispVector([Fixnum.Make(frames),new DoubleFloat(take.Peak),Fixnum.Make(lead)]);
        });
        Register("%mist-record", a=>
        {
            if (a is not [var descriptor,LispVector {Rank:1} drives,string destination,string mode])
                throw new ArgumentException("Expected a compiled MIST scene, drives, output WAV and capsule.");
            int? capsule=mode switch { "LR"=>null, "L"=>0, "R"=>1, _=>throw new ArgumentException("Invalid capsule") };
            var ir=Lookup(descriptor);
            if (drives.Length!=ir.Impulses.Length)
                throw new ArgumentException("Supply one drive per source, in declaration order.");
            var inputs=new StudioRecording.Drive[drives.Length];
            for(int i=0;i<drives.Length;i++)
            {
                if (drives[i] is not LispVector {Rank:1,Length:3} v ||
                    v[1] is not Fixnum channel || channel.Value is <0 or >1)
                    throw new ArgumentException("Expected a MIST drive with channel 0 or 1.");
                double gain=Numerics.Real(v[2]);
                inputs[i]=v[0] switch
                {
                    LispString path=>new(path.Value.Length==0?null:path.Value,(int)channel.Value,gain),
                    LispVector { Rank:1, Length:>=2 and <=24001 } wave when channel.Value==0 =>
                        new(null,0,gain,Numerics.Samples(wave)),
                    _=>throw new ArgumentException("Expected a WAV path, impulse or sampled wave.")
                };
            }
            var take=ir.Record(inputs,destination,cancellation(),capsule);
            double peak=capsule==null ? take.Peak : (capsule==0 ? take.Left : take.Right).Max(x=>Math.Abs(x));
            return new LispVector([Fixnum.Make(take.Left.Length), new DoubleFloat(peak)]);
        });
    }
}
