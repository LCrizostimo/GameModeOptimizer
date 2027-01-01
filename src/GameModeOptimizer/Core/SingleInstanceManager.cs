using System;
using System.Threading;

namespace GameModeOptimizer.Core;

/// <summary>
/// Garante instância única via Mutex e permite que uma segunda abertura
/// sinalize a instância já ativa para exibir a janela principal.
/// </summary>
public sealed class SingleInstanceManager : IDisposable
{
    private const string MutexName = @"Global\GameModeOptimizer_SingleInstance_Mutex";
    private const string ActivateEventName = @"Global\GameModeOptimizer_Activate_Event";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private RegisteredWaitHandle? _waitRegistration;
    private bool _ownsMutex;

    public bool IsFirstInstance { get; }

    public event Action? ActivateRequested;

    public SingleInstanceManager()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        IsFirstInstance = createdNew;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
    }

    public void StartListening()
    {
        if (!IsFirstInstance)
            return;

        _waitRegistration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => ActivateRequested?.Invoke(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void SignalFirstInstance()
    {
        try
        {
            _activateEvent.Set();
        }
        catch
        {
            // Ignora se o evento ainda não estiver acessível
        }
    }

    public void Dispose()
    {
        _waitRegistration?.Unregister(null);
        _activateEvent.Dispose();

        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Thread diferente da criadora
            }
            _ownsMutex = false;
        }

        _mutex.Dispose();
    }
}
