using System;
using System.Threading;

namespace NetEngine.App.Services;

/// <summary>Single-instance guard with a named event that brings the existing window to front.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly Thread? _listener;
    private volatile bool _stopped;

    public bool IsFirstInstance { get; }
    public event Action? ActivationRequested;

    /// <param name="waitForExistingMs">
    /// For an elevated relaunch: wait briefly for the old instance to finish shutting down and
    /// release the mutex instead of treating the new process as a second instance.
    /// </param>
    public SingleInstance(string id, int waitForExistingMs = 0)
    {
        var name = $"Local\\{id}.Mutex";
        var deadline = Environment.TickCount64 + Math.Max(0, waitForExistingMs);
        bool createdNew;

        while (true)
        {
            _mutex = new Mutex(initiallyOwned: true, name, out createdNew);
            if (createdNew || Environment.TickCount64 >= deadline)
            {
                break;
            }

            _mutex.Dispose();
            Thread.Sleep(100);
        }

        IsFirstInstance = createdNew;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\{id}.Show");

        if (IsFirstInstance)
        {
            _listener = new Thread(ListenLoop) { IsBackground = true, Name = "NetEngine.SingleInstance" };
            _listener.Start();
        }
        else
        {
            _showEvent.Set();
        }
    }

    private void ListenLoop()
    {
        while (!_stopped)
        {
            try
            {
                if (_showEvent.WaitOne(500))
                {
                    ActivationRequested?.Invoke();
                }
            }
            catch
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        _stopped = true;
        if (IsFirstInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore.
            }
        }

        _showEvent.Dispose();
        _mutex.Dispose();
    }
}
