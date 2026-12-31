using System.Runtime.InteropServices;
using Zox.Core.Network;

namespace Zox.App;

/// <summary>
/// One open WinDivert handle capturing the Roblox client's outbound UDP. It
/// serves both network features through one packet path so they compose
/// cleanly and never fight over the same traffic:
///
///   * CHARACTER DESYNC - outside a keep-alive pulse, an outbound packet whose
///     payload matches <see cref="CharacterDesync.IsMovementPayload"/> is
///     simply not sent back into the stack. Other packets pass.
///   * FAKE LAG - every outbound packet is queued for the configured delay
///     (50-500 ms) and then reinjected in FIFO order. A packet captured while
///     the queue is non-empty joins the back of the queue even if the delay
///     was just switched off, so ordering is never broken.
///
/// The queue is bounded (1024 packets); when it is full the new packet is
/// sent immediately instead of growing memory. Every exit path drains or
/// frees queued packets and closes the handle, so traffic is never left
/// filtered.
/// </summary>
internal sealed class CharacterDesyncEngine : IDisposable
{
    private const int QueueCapacity = 1024;
    private const int AddressSize = WinDivert.AddressSize;
    // 2 MiB packet arena: 1024 slots x 2048 bytes covers any normal Roblox
    // UDP datagram. A jumbo datagram larger than this is passed straight
    // through instead of growing the queue or allocating per packet.
    private const int MaxQueuedPacketBytes = 2048;

    private readonly IntPtr _handle;
    private readonly Thread _recvThread;
    private readonly Thread _flushThread;
    private readonly DesyncPulseTimer _pulse;

    // Ring buffer over two fixed unmanaged blocks allocated once when the
    // engine starts and freed once when it stops: no per-packet alloc/free
    // churn while fake lag is active, and no fixed 64 KB x 1024 reservation.
    private readonly object _queueGate = new();
    private readonly IntPtr _packetBlock;
    private readonly IntPtr _addressBlock;
    private readonly int[] _slotLength = new int[QueueCapacity];
    private readonly long[] _slotDue = new long[QueueCapacity];
    private int _head;
    private int _tail;
    private int _count;

    private readonly AutoResetEvent _flushWake = new(false);

    private volatile bool _stopping;
    private int _closed;
    private volatile string _failure = "";

    private int _dropEnabled;
    private int _delayMs;

    private long _dropped;
    private long _delayed;
    private long _passed;

    private CharacterDesyncEngine(IntPtr handle, int pulseIntervalMs)
    {
        _handle = handle;
        _packetBlock = Marshal.AllocHGlobal(QueueCapacity * MaxQueuedPacketBytes);
        try
        {
            _addressBlock = Marshal.AllocHGlobal(QueueCapacity * AddressSize);
        }
        catch
        {
            Marshal.FreeHGlobal(_packetBlock);
            throw;
        }
        _pulse = new DesyncPulseTimer(pulseIntervalMs);
        _recvThread = new Thread(ReceiveLoop)
        {
            IsBackground = true,
            Name = "Zox.WinDivert.Recv",
            Priority = ThreadPriority.AboveNormal,
        };
        _flushThread = new Thread(FlushLoop)
        {
            IsBackground = true,
            Name = "Zox.WinDivert.Flush",
            Priority = ThreadPriority.AboveNormal,
        };
    }

    public bool IsAlive => _failure.Length == 0 && Volatile.Read(ref _closed) == 0;

    public string Failure => _failure;

    public long Dropped => Interlocked.Read(ref _dropped);
    public long Delayed => Interlocked.Read(ref _delayed);
    public long Passed => Interlocked.Read(ref _passed);

    /// <summary>When character desync's next keep-alive pulse opens, TickCount64 clock.</summary>
    public long NextPulseAtMs => _pulse.NextPulseAtMs;

    /// <summary>Character desync drop on/off. Safe to change live from the host loop.</summary>
    public bool DropEnabled
    {
        get => Volatile.Read(ref _dropEnabled) != 0;
        set => Volatile.Write(ref _dropEnabled, value ? 1 : 0);
    }

    /// <summary>Fake lag queue delay in milliseconds; 0 disables queueing.</summary>
    public int DelayMs
    {
        get => Volatile.Read(ref _delayMs);
        set => Volatile.Write(ref _delayMs, Math.Clamp(value, 0, FakeLag.MaxDelayMs));
    }

    /// <summary>Changed when the Roblox log says the server is direct RCC rather than UDMUX.</summary>
    public int PulseIntervalMs
    {
        get => _pulse.IntervalMs;
        set => _pulse.IntervalMs = value;
    }

    /// <summary>
    /// Open the filter and start capture. Returns null with a reason when the
    /// runtime cannot load or WinDivertOpen fails; never throws.
    /// </summary>
    public static CharacterDesyncEngine? Start(string filter, int pulseIntervalMs, out string error)
    {
        if (!WinDivert.TryEnsureLoaded(out string loadError))
        {
            error = "the bundled WinDivert runtime could not load: " + loadError;
            return null;
        }

        IntPtr handle = WinDivert.Open(filter, out int code);
        if (WinDivert.IsInvalid(handle))
        {
            error = WinDivert.DescribeOpenError(code);
            return null;
        }

        CharacterDesyncEngine engine;
        try
        {
            engine = new CharacterDesyncEngine(handle, pulseIntervalMs);
        }
        catch (Exception ex)
        {
            WinDivert.Close(handle);
            error = "the packet queue could not be allocated: " + ex.Message;
            return null;
        }

        engine._recvThread.Start();
        engine._flushThread.Start();
        error = "";
        return engine;
    }

    /// <summary>Block and close the handle after draining the queue. Safe to call more than once.</summary>
    public void Stop()
    {
        _stopping = true;
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        // Shutdown wakes a blocked WinDivertRecv; the flush thread sees
        // _stopping and sends everything still queued before exiting.
        WinDivert.Shutdown(_handle, WinDivert.ShutdownBoth);
        if (Thread.CurrentThread != _recvThread)
            _recvThread.Join(2000);

        _flushWake.Set();
        if (Thread.CurrentThread != _flushThread)
            _flushThread.Join(2000);

        ClearQueue();
        WinDivert.Close(_handle);
        Marshal.FreeHGlobal(_packetBlock);
        Marshal.FreeHGlobal(_addressBlock);
        _flushWake.Dispose();
    }

    private IntPtr PacketSlot(int index) =>
        IntPtr.Add(_packetBlock, index * MaxQueuedPacketBytes);

    private IntPtr AddressSlot(int index) =>
        IntPtr.Add(_addressBlock, index * AddressSize);

    public void Dispose() => Stop();

    private void ReceiveLoop()
    {
        IntPtr recvPacket = Marshal.AllocHGlobal(WinDivert.MtuMax);
        IntPtr recvAddress = Marshal.AllocHGlobal(AddressSize);
        var managed = new byte[WinDivert.MtuMax];
        try
        {
            _pulse.Reset(Environment.TickCount64);

            while (!_stopping)
            {
                if (!WinDivert.Recv(_handle, recvPacket, WinDivert.MtuMax, out uint length, recvAddress))
                {
                    if (!_stopping)
                    {
                        int code = Marshal.GetLastWin32Error();
                        _failure = code == 0
                            ? "WinDivert stopped receiving packets"
                            : $"WinDivert receive failed (Win32 error {code})";
                    }
                    return;
                }

                if (length == 0 || length > WinDivert.MtuMax)
                    continue;

                Marshal.Copy(recvPacket, managed, 0, (int)length);
                bool outbound =
                    (Marshal.ReadByte(recvAddress, WinDivert.OutboundByteOffset) & WinDivert.OutboundMask) != 0;
                long now = Environment.TickCount64;

                // Character desync: drop the outbound movement payload. This
                // consumes the packet before fake lag can queue it.
                ReadOnlySpan<byte> packetSpan = managed.AsSpan(0, (int)length);
                if (outbound && DropEnabled && !_pulse.IsPulsing(now) &&
                    CharacterDesync.TryGetUdpPayload(packetSpan, out int payloadOffset, out int payloadLength) &&
                    CharacterDesync.IsMovementPayload(
                        packetSpan.Slice(payloadOffset, payloadLength), outbound: true))
                {
                    Interlocked.Increment(ref _dropped);
                    continue;
                }

                int delay = DelayMs;
                bool queue = outbound && (delay > 0 || Volatile.Read(ref _count) > 0);

                if (queue && TryEnqueue(recvPacket, recvAddress, (int)length, now + delay))
                {
                    Interlocked.Increment(ref _delayed);
                    continue;
                }

                if (!SendNow(recvPacket, (uint)length, recvAddress))
                    return;

                Interlocked.Increment(ref _passed);
            }
        }
        catch (Exception ex)
        {
            _failure = "the WinDivert capture thread failed: " + ex.Message;
        }
        finally
        {
            Marshal.FreeHGlobal(recvPacket);
            Marshal.FreeHGlobal(recvAddress);
        }
    }

    private void FlushLoop()
    {
        try
        {
            while (true)
            {
                bool stopping = _stopping;
                bool sent = false;
                bool failed = false;
                int errorCode = 0;
                int slot = -1;
                int waitMs = Timeout.Infinite;

                // Send while holding the queue lock: a slot is not reused until
                // WinDivertSend has finished reading it, so a full ring cannot
                // overwrite a packet that is still being reinjected.
                lock (_queueGate)
                {
                    if (_count > 0)
                    {
                        long due = _slotDue[_head];
                        long now = Environment.TickCount64;
                        if (stopping || due <= now)
                        {
                            slot = _head;
                            int length = _slotLength[slot];
                            IntPtr packet = PacketSlot(slot);
                            IntPtr address = AddressSlot(slot);
                            _head = (_head + 1) % QueueCapacity;
                            _count--;

                            sent = WinDivert.Send(_handle, packet, (uint)length, address);
                            if (!sent && !_stopping)
                            {
                                errorCode = Marshal.GetLastWin32Error();
                                failed = true;
                            }
                        }
                        else
                        {
                            waitMs = (int)Math.Clamp(due - now, 1, 5);
                        }
                    }
                    else if (stopping)
                    {
                        break;
                    }
                }

                if (slot >= 0)
                {
                    if (sent)
                    {
                        Interlocked.Increment(ref _passed);
                    }
                    else if (failed)
                    {
                        _failure = errorCode == 0
                            ? "WinDivert could not reinject a packet"
                            : $"WinDivert could not reinject a packet (Win32 error {errorCode})";
                        return;
                    }
                    continue;
                }

                if (waitMs == Timeout.Infinite)
                    _flushWake.WaitOne();
                else
                    _flushWake.WaitOne(waitMs);
            }
        }
        catch (Exception ex)
        {
            _failure = "the WinDivert flush thread failed: " + ex.Message;
        }
    }

    private bool TryEnqueue(IntPtr recvPacket, IntPtr recvAddress, int length, long dueMs)
    {
        lock (_queueGate)
        {
            if (_count >= QueueCapacity || length > MaxQueuedPacketBytes)
                return false;

            CopyMemory(PacketSlot(_tail), recvPacket, (nuint)length);
            CopyMemory(AddressSlot(_tail), recvAddress, AddressSize);

            _slotLength[_tail] = length;
            _slotDue[_tail] = dueMs;
            _tail = (_tail + 1) % QueueCapacity;
            _count++;
        }

        _flushWake.Set();
        return true;
    }

    private bool SendNow(IntPtr packet, uint length, IntPtr address)
    {
        if (WinDivert.Send(_handle, packet, length, address))
            return true;

        if (!_stopping)
        {
            int code = Marshal.GetLastWin32Error();
            _failure = code == 0
                ? "WinDivert could not reinject a packet"
                : $"WinDivert could not reinject a packet (Win32 error {code})";
        }
        return false;
    }

    private void ClearQueue()
    {
        lock (_queueGate)
        {
            _head = 0;
            _tail = 0;
            _count = 0;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory", SetLastError = false)]
    private static extern void CopyMemory(IntPtr destination, IntPtr source, nuint length);
}
