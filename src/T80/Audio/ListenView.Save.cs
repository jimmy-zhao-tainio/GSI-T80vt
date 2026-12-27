namespace T80.Audio;

internal sealed partial class ListenView
{
    private bool CanSave => !listening && !playing && rendering == null && measurement == null &&
        !SettingUp && !ShowResponse && !Sweeping && sweepFile == null && input != ListenSource.Demo &&
        tape.End > tape.First;

    internal void SaveCapture(string path)
    {
        if (!CanSave) throw new InvalidOperationException("Hold a recording first");
        // Preserve the actual time samples, including polarity and level.
        var samples = tape.Slice(Selection?.Start ?? tape.First, Selection?.End ?? tape.End);
        Acoustics.StudioAudio.Save(path, Rate, Array.ConvertAll(samples, x => (double)x));
    }

    private void ChooseSave()
    {
        using var picker = new SaveFileDialog
        {
            Title = "Save recording as a new WAV",
            Filter = "Wave audio (*.wav)|*.wav",
            FileName = $"Listen-{(measuring ? Signal.ToString() : input.ToString())}-{DateTime.Now:yyyyMMdd-HHmmss}.wav",
            DefaultExt = "wav", RestoreDirectory = true, OverwritePrompt = false
        };
        if (picker.ShowDialog(Form.ActiveForm) != DialogResult.OK) return;
        try
        {
            SaveCapture(picker.FileName);
            error = null;
        }
        catch (Exception e) when (SetupError(e) || e is InvalidDataException)
        {
            error = File.Exists(picker.FileName) ? "File exists. Choose a new name." : e.Message;
        }
    }
}
