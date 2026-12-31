using Zox.Core.Multi;
using Xunit;

namespace Zox.Core.Tests.Multi;

public class RobloxLogParsingTests
{
    private static long UtcMs(int year, int month, int day, int hour, int minute, int second, int ms = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, second, ms, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Theory]
    [InlineData("0.751.0.7511608_20261230T144120Z_Player_50A35_last.log", true)]
    [InlineData("0.751.0.7511608_20261230T144120Z_Player_50A35_CrashHandler_last.log", false)]
    [InlineData("0.751.0.7511608_20261230T144120Z_Player_50A35.log", false)]
    [InlineData("random.txt", false)]
    [InlineData("", false)]
    public void Player_log_name_filter(string name, bool expected)
    {
        Assert.Equal(expected, RobloxLogParsing.IsPlayerLogName(name));
    }

    [Fact]
    public void Player_log_name_started_reads_utc_stamp()
    {
        long? started = RobloxLogParsing.PlayerLogNameStartedUnixMs(
            "0.751.0.7511608_20261230T144120Z_Player_50A35_last.log");
        Assert.Equal(UtcMs(2026, 12, 30, 14, 41, 20), started);
    }

    [Fact]
    public void Header_skips_file_warning_and_derives_origin_time()
    {
        string text =
            "This file is a log of the Roblox engine.\n" +
            "2026-12-30T14:41:20.900Z,0.900881,1234,6,Info [FLog::Output] hello\n";
        var header = RobloxLogParsing.ParseLogHeader(text);
        Assert.NotNull(header);
        Assert.Equal(0x1234u, header!.Value.ThreadId);
        Assert.Equal(UtcMs(2026, 12, 30, 14, 41, 20, 900) - 901, header.Value.OriginUnixMs);
    }

    [Fact]
    public void Header_rejects_lines_without_numeric_prefix()
    {
        Assert.Null(RobloxLogParsing.ParseLogHeader("nope\n2026-12-30T14:41:20.900Z,notanumber,1234,6"));
        Assert.Null(RobloxLogParsing.ParseLogHeader(""));
    }

    [Fact]
    public void Join_and_load_time_lines_give_user_place_and_job()
    {
        var identity = new RobloxLogIdentity();
        identity.Absorb(
            "2026-12-30T14:41:42.706Z,22.706032,34c4,6 [FLog::Output] ! Joining game '1574dd92-0e6d-4d2c-8567-dc94236a2f81' place 113264082193197 at 10.35.2.148\n" +
            "2026-12-30T14:41:42.706Z,22.706032,34c4,6 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:113264082193197, join_time:2.73, universeid:8220026920, referral_page:Home, sid:b4d68134-5004-4913-b865-734225cd009f, clienttime:1798641702.57, userid:7860611157, \n");

        Assert.Equal(7860611157L, identity.UserId);
        Assert.Equal(113264082193197L, identity.PlaceId);
        Assert.Equal("1574dd92-0e6d-4d2c-8567-dc94236a2f81", identity.JobId);
        Assert.True(identity.IsInServer);
        Assert.False(identity.IsDisconnected);
    }

    [Fact]
    public void User_id_can_come_from_join_script_url()
    {
        var encoded = new RobloxLogIdentity();
        encoded.Absorb("""2026-12-30T10:00:00.000Z,1.0,0x10,6 [FLog::Output] doTeleport: joinScriptUrl ticket={"UserId"%3a75444209,"PlaceId"%3a123}""");
        Assert.Equal(75444209L, encoded.UserId);

        var plain = new RobloxLogIdentity();
        plain.Absorb("""2026-12-30T10:00:00.000Z,1.0,10,6 [FLog::Output] joinScriptUrl {"UserId":998877}""");
        Assert.Equal(998877L, plain.UserId);
    }

    [Fact]
    public void Disconnect_within_teleport_grace_is_not_a_leave()
    {
        var identity = new RobloxLogIdentity();
        identity.Absorb(
            "2026-12-30T14:41:42.706Z,22.706032,34c4,6 [FLog::Output] ! Joining game 'old-job' place 1818 at 10.0.0.1\n" +
            "2026-12-30T14:41:43.000Z,23.000000,34c4,6 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:1818, userid:42, \n" +
            "2026-12-30T14:41:44.706Z,24.706032,2cd0,6,Info [DFLog::NetworkClient] Client:Disconnect\n");

        Assert.False(identity.IsDisconnected);
        Assert.True(identity.IsInServer);
    }

    [Fact]
    public void Disconnect_after_join_marks_client_not_in_server_until_next_join()
    {
        var identity = new RobloxLogIdentity();
        identity.Absorb(
            "2026-12-30T14:41:42.706Z,22.706032,34c4,6 [FLog::Output] ! Joining game 'job-a' place 1818 at 10.0.0.1\n" +
            "2026-12-30T14:41:43.000Z,23.000000,34c4,6 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:1818, userid:42, \n" +
            "2026-12-30T14:44:39.616Z,199.616028,2cd0,6,Info [DFLog::NetworkClient] Client:Disconnect\n" +
            "2026-12-30T14:44:39.619Z,199.619019,34c4,7 [FLog::Network] Time to disconnect replication data: 0.074300\n");

        Assert.True(identity.IsDisconnected);
        Assert.False(identity.IsInServer);

        identity.Absorb(
            "2026-12-30T14:45:00.000Z,220.000000,34c4,6 [FLog::Output] ! Joining game 'job-b' place 920587237 at 10.0.0.2\n" +
            "2026-12-30T14:45:00.000Z,220.000000,34c4,6 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:920587237, userid:42, \n");

        Assert.False(identity.IsDisconnected);
        Assert.True(identity.IsInServer);
        Assert.Equal("job-b", identity.JobId);
        Assert.Equal(920587237L, identity.PlaceId);
    }

    [Fact]
    public void MatchLogsToProcesses_uses_header_thread_then_unique_time_fallback()
    {
        var processes = new[]
        {
            new ProcessCandidate(100, 1_000_000),
            new ProcessCandidate(200, 2_000_000),
            new ProcessCandidate(300, 3_000_000),
            new ProcessCandidate(400, 3_000_500),
        };
        var logs = new[]
        {
            // pid 100 by thread owner 0x10, origin 1.1s after creation (within window)
            new RobloxLogHeader(0x10, 1_000_100),
            // pid 200 has no live thread entry; unique start-time match at +4s
            new RobloxLogHeader(0x99, 2_004_000),
            // pid 300 and a phantom process share this log's time window -> ambiguity, no match
            new RobloxLogHeader(0x98, 3_001_000),
        };
        var owners = new Dictionary<uint, int> { [0x10] = 100, [0x99] = 999 };

        var matched = RobloxClientScanner.MatchLogsToProcesses(processes, logs, owners);

        Assert.Equal(0, matched[100]);
        Assert.Equal(1, matched[200]);
        Assert.False(matched.ContainsKey(300));
    }

    [Fact]
    public void SystemMemory_reads_physical_total_and_available()
    {
        var memory = SystemMemory.Read();
        Assert.True(memory.TotalBytes > 0);
        Assert.InRange(memory.AvailableBytes, 0, memory.TotalBytes);
    }

    [Fact]
    public void MatchLogsToProcesses_rejects_thread_match_outside_start_window()
    {
        var processes = new[] { new ProcessCandidate(100, 1_000_000) };
        var logs = new[] { new RobloxLogHeader(0x10, 2_000_000) };
        var owners = new Dictionary<uint, int> { [0x10] = 100 };

        var matched = RobloxClientScanner.MatchLogsToProcesses(processes, logs, owners);
        Assert.Empty(matched);
    }
}
