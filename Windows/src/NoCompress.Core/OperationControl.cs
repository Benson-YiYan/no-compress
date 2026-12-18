namespace NoCompress.Core;

public sealed class OperationControl : IDisposable
{
    private readonly ManualResetEventSlim _resume = new(initialState: true);
    private volatile bool _cancelled;

    public bool IsPaused => !_resume.IsSet;

    public void Pause() => _resume.Reset();

    public void Resume() => _resume.Set();

    public void Cancel()
    {
        _cancelled = true;
        _resume.Set();
    }

    public void Checkpoint()
    {
        _resume.Wait();
        if (_cancelled) throw new OperationCanceledException("操作已取消。");
    }

    public void Dispose() => _resume.Dispose();
}
