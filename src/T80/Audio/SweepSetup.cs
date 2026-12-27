using NAudio.CoreAudioApi;

namespace T80.Audio;

internal sealed record SweepEndpoint(string Id,string Name);

internal sealed record SweepDevices(SweepEndpoint[] Inputs,SweepEndpoint[] Outputs)
{
    internal static SweepDevices Scan()
    {
        try
        {
            using var devices=new MMDeviceEnumerator();
            SweepEndpoint[] Active(DataFlow flow)
            {
                var list=new List<SweepEndpoint>();
                foreach (var endpoint in devices.EnumerateAudioEndPoints(flow,DeviceState.Active))
                using (endpoint) list.Add(new(endpoint.ID,endpoint.FriendlyName));
                if (list.Count>1 && devices.HasDefaultAudioEndpoint(flow,Role.Multimedia))
                {
                    using var preferred=devices.GetDefaultAudioEndpoint(flow,Role.Multimedia);
                    return list.OrderByDescending(d=>d.Id==preferred.ID).ToArray();
                }
                return list.ToArray();
            }
            return new(Active(DataFlow.Capture),Active(DataFlow.Render));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            throw new IOException("Cannot enumerate audio devices",ex);
        }
    }
}

// Store endpoint IDs, not list positions. A disconnected device remains the
// selected device until the operator explicitly switches away from it.
internal sealed class SweepSetup(string file,Func<SweepDevices> scan)
{
    private const string Header="T80 LISTEN 1";
    private readonly Dictionary<string,string> files=new(StringComparer.OrdinalIgnoreCase);
    private SweepDevices active=new([],[]);
    private bool loaded;
    internal SweepEndpoint? Mic { get; private set; }
    internal SweepEndpoint? Output { get; private set; }
    internal string? Calibration=>Mic==null ? null : files.GetValueOrDefault(Mic.Id);
    internal bool MicOnline=>active.Inputs.Any(d=>d.Id==Mic?.Id);
    internal bool OutputOnline=>active.Outputs.Any(d=>d.Id==Output?.Id);

    internal static SweepSetup Local()=>new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GSI-T80vt","listen-sweep"),SweepDevices.Scan);

    internal void Refresh()
    {
        if (!loaded)
        {
            if (File.Exists(file))
            {
                string[] lines=File.ReadAllLines(file);
                if (lines.Length<5 || lines.Length%2!=1 || lines[0]!=Header)
                    throw new IOException("Invalid LISTEN device settings");
                if (lines[1].Length>0) Mic=new(lines[1],lines[2]);
                if (lines[3].Length>0) Output=new(lines[3],lines[4]);
                for (int i=5;i<lines.Length;i+=2) files[lines[i]]=lines[i+1];
            }
            loaded=true;
        }
        active=scan();
        Mic=Select(active.Inputs,Mic,"UMIK");
        Output=Select(active.Outputs,Output,"Flex");
    }

    private static SweepEndpoint? Select(SweepEndpoint[] list,SweepEndpoint? chosen,string match)
    {
        if (chosen!=null) return list.FirstOrDefault(e=>e.Id==chosen.Id)??chosen;
        // Match ROOM's first-use preference when exactly one device qualifies.
        var matches=list.Where(e=>e.Name.Contains(match,StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length==1 ? matches[0] : list.FirstOrDefault();
    }

    internal void Cycle(bool mic,int delta)
    {
        var list=mic ? active.Inputs : active.Outputs;
        if (list.Length==0) throw new IOException(mic?"No microphone connected":"No playback device connected");
        int index=Array.FindIndex(list,e=>e.Id==(mic?Mic:Output)?.Id);
        int next=index<0?0:(index+delta+list.Length)%list.Length;
        if (mic) Mic=list[next]; else Output=list[next];
        Save();
    }

    internal void SetCalibration(string? path)
    {
        if (Mic==null) throw new IOException("Select a microphone first");
        if (path==null) files.Remove(Mic.Id);
        else
        {
            path=Path.GetFullPath(path);
            _=MicCalibration.Read(path);
            files[Mic.Id]=path;
        }
        Save();
    }

    internal MicCalibration? Prepare(bool calibrate=true)
    {
        Refresh();
        if (!MicOnline) throw new IOException("Microphone offline");
        if (!OutputOnline) throw new IOException("Playback device offline");
        var curve=calibrate && Calibration is { } path ? MicCalibration.Read(path) : null;
        Save();
        return curve;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary=file+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllLines(temporary,[Header,Mic?.Id??"",Mic?.Name??"",Output?.Id??"",Output?.Name??"",
                ..files.SelectMany(item=>new[]{item.Key,item.Value})]);
            File.Move(temporary,file,true);
        }
        finally { File.Delete(temporary); }
    }
}
