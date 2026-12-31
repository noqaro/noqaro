using R3;

namespace Noqaro.Kernel;

public sealed class SignalStream<T> : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Subject<T> _subject = new();
    private int _activeEmitters;
    private bool _closing;
    private bool _subjectDisposed;

    public bool IsDisposed
    {
        get
        {
            lock (_gate)
                return _closing;
        }
    }

    public Observable<T> AsObservable() => _subject;

    public IDisposable Subscribe(Observer<T> observer) => _subject.Subscribe(observer);

    public bool Emit(T value)
    {
        lock (_gate)
        {
            if (_closing)
                return false;

            _activeEmitters++;
        }

        try
        {
            _subject.OnNext(value);
            return true;
        }
        finally
        {
            var disposeNow = false;
            lock (_gate)
            {
                _activeEmitters--;
                if (_closing && _activeEmitters == 0 && !_subjectDisposed)
                {
                    _subjectDisposed = true;
                    disposeNow = true;
                }
            }

            if (disposeNow)
            {
                _subject.OnCompleted();
                _subject.Dispose();
            }
        }
    }

    public void Dispose()
    {
        var disposeNow = false;
        lock (_gate)
        {
            if (_closing)
                return;

            _closing = true;
            if (_activeEmitters == 0 && !_subjectDisposed)
            {
                _subjectDisposed = true;
                disposeNow = true;
            }
        }

        if (disposeNow)
        {
            _subject.OnCompleted();
            _subject.Dispose();
        }
    }

    public static implicit operator Observable<T>(SignalStream<T> stream) => stream._subject;
}
