namespace Virgil.Core.Operations;

// Garde au plus un rappel en file vers le contexte : seule la dernière valeur est livrée.
public sealed class LatestValueProgress<T>(Action<T> report, SynchronizationContext? context) : IProgress<T> where T : class
{
    private readonly object _sync = new();
    private T? _pending;
    private bool _flushQueued;

    public void Report(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (context is null || SynchronizationContext.Current == context)
        {
            lock (_sync) _pending = null;
            report(value);
            return;
        }

        lock (_sync)
        {
            _pending = value;
            if (_flushQueued) return;
            _flushQueued = true;
        }

        context.Post(_ => Flush(), null);
    }

    private void Flush()
    {
        T? latest;
        lock (_sync)
        {
            latest = _pending;
            _pending = null;
            _flushQueued = false;
        }

        if (latest is not null) report(latest);
    }
}
