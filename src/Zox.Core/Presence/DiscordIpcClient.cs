using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Zox.Core.Presence;

/// <summary>
/// The smallest Discord Rich Presence client that works, written against the
/// documented IPC protocol instead of a third-party SDK.
///
/// Discord listens on <c>\\.\pipe\discord-ipc-0</c> .. <c>-9</c>. Every message
/// is an 8-byte header (little-endian opcode + little-endian payload length)
/// followed by a UTF-8 JSON body. Opcode 0 is the handshake
/// (<c>{"v":1,"client_id":"..."}</c>), opcode 1 is a frame carrying commands.
/// The READY reply arrives as a DISPATCH frame, so the handshake is not
/// complete until that frame is read — sending SET_ACTIVITY before it is
/// silently dropped by Discord.
///
/// Verified shape, not a live connection: Discord is not required to build or
/// test this. Whatever goes wrong (not running, no Rich Presence on a modded
/// client, a closed pipe) is a false return, never an exception escaping.
/// </summary>
public sealed class DiscordIpcClient : IDisposable
{
    private const int OpHandshake = 0;
    private const int OpFrame = 1;

    private const int MaxPayload = 64 * 1024;

    private readonly string _clientId;
    private readonly object _gate = new();

    private NamedPipeClientStream? _pipe;
    private bool _disposed;

    public DiscordIpcClient(string clientId) => _clientId = (clientId ?? "").Trim();

    public bool IsConnected
    {
        get
        {
            lock (_gate)
                return _pipe is { IsConnected: true };
        }
    }

    /// <summary>Find a Discord pipe, handshake, and wait for READY.</summary>
    public bool Connect()
    {
        Dispose();

        // Dispose() seals the instance against further writes; a reconnect is a
        // fresh connection on the SAME instance, so un-seal it here.
        lock (_gate)
            _disposed = false;

        if (!OperatingSystem.IsWindows() || _clientId.Length == 0)
            return false;

        for (int index = 0; index < 10; index++)
        {
            var pipe = new NamedPipeClientStream(
                ".", $"discord-ipc-{index}", PipeDirection.InOut, PipeOptions.None);

            try
            {
                pipe.Connect(120);      // Discord either has the pipe or it does not
                Write(pipe, OpHandshake,
                    JsonSerializer.Serialize(new { v = 1, client_id = _clientId }));

                if (!WaitForReady(pipe))
                {
                    pipe.Dispose();
                    continue;
                }

                lock (_gate)
                    _pipe = pipe;
                return true;
            }
            catch (Exception)
            {
                // Timeout, closed pipe, or a client that is not listening on this
                // index. Try the next one; never surface it.
                pipe.Dispose();
            }
        }

        return false;
    }

    /// <summary>Push an activity. Discord does not acknowledge it, so a write is the proof.</summary>
    public bool SetActivity(DiscordActivity activity)
    {
        lock (_gate)
        {
            if (_disposed || _pipe is not { IsConnected: true } pipe)
                return false;

            try
            {
                Write(pipe, OpFrame, Payload(activity));
                return true;
            }
            catch (Exception)
            {
                DisposeLocked();
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
            DisposeLocked();
    }

    private void DisposeLocked()
    {
        _disposed = true;
        try
        {
            _pipe?.Dispose();
        }
        catch (Exception)
        {
            // closing a broken pipe is not a failure worth reporting
        }
        _pipe = null;
    }

    // ------------------------------------------------------------- protocol

    private static string Payload(DiscordActivity activity)
    {
        var body = new Dictionary<string, object>
        {
            ["details"] = activity.Details,
            ["state"] = activity.State,
        };

        if (activity.StartedUnix is long start)
            body["timestamps"] = new Dictionary<string, object> { ["start"] = start };

        var command = new Dictionary<string, object>
        {
            ["cmd"] = "SET_ACTIVITY",
            ["args"] = new Dictionary<string, object>
            {
                ["pid"] = Environment.ProcessId,
                ["activity"] = body,
            },
            ["nonce"] = Guid.NewGuid().ToString(),
        };

        return JsonSerializer.Serialize(command);
    }

    private static void Write(Stream pipe, int opcode, string json)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] header = new byte[8];
        BitConverter.GetBytes(opcode).CopyTo(header, 0);
        BitConverter.GetBytes(payload.Length).CopyTo(header, 4);

        pipe.Write(header, 0, header.Length);
        pipe.Write(payload, 0, payload.Length);
        pipe.Flush();
    }

    private static bool WaitForReady(Stream pipe)
    {
        // A new Discord may take a moment to answer. Anything else the pipe
        // emits before READY (an error frame, a stale event) is ignored.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!ReadFrame(pipe, out string json))
                return false;
            if (json.Contains("\"READY\"", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool ReadFrame(Stream pipe, out string json)
    {
        json = "";
        pipe.ReadTimeout = 800;

        byte[] header = new byte[8];
        if (!ReadExact(pipe, header, header.Length))
            return false;

        int length = BitConverter.ToInt32(header, 4);
        if (length <= 0 || length > MaxPayload)
            return false;

        byte[] payload = new byte[length];
        if (!ReadExact(pipe, payload, payload.Length))
            return false;

        json = Encoding.UTF8.GetString(payload);
        return true;
    }

    private static bool ReadExact(Stream pipe, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = pipe.Read(buffer, read, count - read);
            if (n <= 0)
                return false;
            read += n;
        }
        return true;
    }
}
