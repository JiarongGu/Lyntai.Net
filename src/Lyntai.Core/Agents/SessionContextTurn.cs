using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Lyntai.Agents;

/// <summary>What is known here of a turn that holds a context. One whose process is gone holds none, so it is never handed out.</summary>
public enum SessionContextTurnState
{
    /// <summary>Nobody here can tell: it was begun on another machine, or its process may not be looked at. Lyntai guesses no
    /// deadline: ask it to hand over (<see cref="SessionContextLog.AskToHandOverAsync"/>), or decide.</summary>
    Unknown = 0,

    /// <summary>Its process is alive on this machine, and has not let go of it.</summary>
    Running,
}

/// <summary>A turn on a <see cref="SessionContext"/>: who is at work on it, and where.</summary>
/// <param name="Id">The turn's id.</param>
/// <param name="Agent">Which agent, through which door and account.</param>
/// <param name="By">Who asked for it, as the host names them; null = nobody in particular.</param>
/// <param name="Since">When it began, on the store's clock.</param>
/// <param name="Machine">The machine its process runs on.</param>
/// <param name="ProcessId">The process of the application that runs it, not the agent's.</param>
/// <param name="State">Whether it runs, or nobody here can tell.</param>
public sealed record SessionContextTurn(
    string Id, AgentConversationSource Agent, string? By, DateTimeOffset Since, string Machine, int ProcessId, SessionContextTurnState State);

/// <summary>A piece of work with something left to do, as <see cref="SessionContextLog.LeftOffAsync"/> finds it.</summary>
/// <param name="ContextId">Which context.</param>
/// <param name="Context">The context as it now stands; <see cref="SessionContext.LeftOff"/> is what is left.</param>
/// <param name="Holder">The turn at work on it now, or one nobody here can tell about; null when it is free to go on with.</param>
public sealed record SessionContextLeftOff(string ContextId, SessionContext Context, SessionContextTurn? Holder)
{
    /// <summary>The requests that are not <see cref="SessionContextRequestState.Closed"/>, oldest first: those still to be done, and those
    /// whose answer nobody has handed back.</summary>
    public IReadOnlyList<SessionContextRequest> Requests { get; init; } = [];
}

/// <summary>The process a turn runs in, told apart from a later one under the same number by when it started.</summary>
/// <param name="Machine">The machine's name.</param>
/// <param name="Space">Where its number means something: two systems, or two containers, can share a machine's name.</param>
/// <param name="Id">The process id.</param>
/// <param name="Name">What it is called, which the system tells of a process whose start it will not.</param>
/// <param name="Started">When it started, in whatever unit the system counts exactly; null when it would not say.</param>
internal sealed record TurnProcess(string Machine, string Space, int Id, string? Name, string? Started)
{
    // the turns of this process that have not been let go of: one missing here is over, whatever the record says
    private static readonly ConcurrentDictionary<string, byte> Turns = new(StringComparer.Ordinal);

    public static TurnProcess Current { get; } = Look(Environment.ProcessId) is var (_, name, started)
        ? new(Environment.MachineName, OwnSpace(), Environment.ProcessId, name, started) : null!;

    public static void Hold(string turnId) => Turns[turnId] = 0;

    public static void LetGo(string turnId) => Turns.TryRemove(turnId, out _);

    /// <summary>What is known here of a turn of this process that has no end; null when it is over all the same: its process is gone, or
    /// let go of it without a word.</summary>
    public SessionContextTurnState? State(string turnId)
    {
        if (Machine != Current.Machine || Space != Current.Space) return SessionContextTurnState.Unknown;
        if (Id == Current.Id && Started == Current.Started) return Turns.ContainsKey(turnId) ? SessionContextTurnState.Running : null;
        var (alive, name, started) = Look(Id);
        if (!alive || name is not null && Name is not null && name != Name) return null;   // or its number was given out again
        return started is null || Started is null ? SessionContextTurnState.Unknown
            : started == Started ? SessionContextTurnState.Running : null;
    }

    private static (bool Alive, string? Name, string? Started) Look(int id)
    {
        string? name = null;
        try
        {
            // the system's own answer to whether the number is taken; it says so for another user's process too
            using var process = Process.GetProcessById(id);
            name = process.ProcessName;
            if (!OperatingSystem.IsLinux()) return (true, name, process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));

            // field 22, counted from boot: a start read as a time of day moves when the clock is set. The name before it may hold anything
            var stat = File.ReadAllText($"/proc/{id.ToString(CultureInfo.InvariantCulture)}/stat");
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            // one that has ended keeps its number until its parent collects it, which the first process of a container may never do
            return fields[0] is "Z" or "X" ? (false, null, null) : (true, name, fields[19]);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (false, null, null);   // no such process, or it left while it was being looked at
        }
        catch (Exception)
        {
            return (true, name, null);    // there is one, and it is not ours to look at
        }
    }

    private static string OwnSpace()
    {
        if (!OperatingSystem.IsLinux()) return OperatingSystem.IsWindows() ? "windows" : "unix";
        return LinuxSpace(Told(() => new FileInfo("/proc/self/ns/pid").LinkTarget), Told(() => File.ReadAllText("/etc/machine-id")),
            Told(() => File.ReadAllText("/proc/sys/kernel/random/boot_id")));

        static string? Told(Func<string?> read)
        {
            try
            {
                return read()?.Trim() is { Length: > 0 } text ? text : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    private const string FirstNamespace = "pid:[4026531836]";   // a constant of the kernel

    /// <summary>A namespace is a number, and every system counts alike: the first is the same everywhere and a container's often is, so the
    /// system is named beside it. The first is named by the id that outlives a restart, since what ran before one is known to be gone. Any
    /// other ends with its system, and a container's id may be its image's, so it is named by the start of the system.</summary>
    internal static string LinuxSpace(string? processes, string? machineId, string? bootId)
    {
        if (machineId == "uninitialized") machineId = null;
        var system = processes is null or FirstNamespace ? machineId ?? bootId : bootId ?? machineId;
        // the id is the machine's own secret (machine-id(5)), so what is kept is made from it
        var named = system is null ? "" : $" {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"lyntai turn {system}")))[..16]}";
        return (processes ?? "linux") + named;
    }
}
