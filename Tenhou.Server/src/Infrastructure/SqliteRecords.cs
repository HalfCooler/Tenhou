using System.Collections.Generic;

namespace Tenhou.Server.Infrastructure;

public sealed record SqliteMigration(int Version, string Name, string Sql);

public sealed class PlayerRow
{
    public required string PlayerId { get; init; }
    public required string Kind { get; init; }
    public required string PublicName { get; init; }
    public required string Gender { get; init; }
    public int Played { get; init; }
    public long? MembershipUntilMs { get; init; }
    public long CreatedAtMs { get; init; }
    public long UpdatedAtMs { get; init; }
}

public sealed class IdentityRow
{
    public required string IdentityId { get; init; }
    public required string PlayerId { get; init; }
    public required string Kind { get; init; }
    public required string Value { get; init; }
}

public sealed class CredentialRow
{
    public required string PlayerId { get; init; }
    public required string Algorithm { get; init; }
    public required string SaltHex { get; init; }
    public required string HashHex { get; init; }
    public int Iterations { get; init; }
}

public sealed class SessionRow
{
    public required string SessionId { get; init; }
    public required string PlayerId { get; init; }
    public required string OriginLobby { get; init; }
    public string? SourceToken { get; init; }
    public bool PracticePanel { get; init; }
    public int Room { get; init; }
}

public sealed class RoomRow
{
    public int Number { get; init; }
    public required string OwnerPlayerId { get; init; }
    public bool FullTable { get; init; }
    public required string Rule { get; init; }
    public required string OptionsJson { get; init; }
    public int Revision { get; init; }
}

public sealed class ContestEntryRow
{
    public required string PlayerId { get; init; }
    public required string ContestId { get; init; }
    public long StartsAtMs { get; init; }
}

public sealed class RecoveryLinkRow
{
    public required string RecoveryId { get; init; }
    public required string PlayerId { get; init; }
    public required string SessionId { get; init; }
    public required string TokenHash { get; init; }
    public string? TableId { get; init; }
    public int? Seat { get; init; }
    public long? ExpiresAtMs { get; init; }
}

public sealed class PlayerStatsRow
{
    public required string PlayerId { get; init; }
    public required string Category { get; init; }
    public int RuleVersion { get; init; }
    public int Level { get; init; }
    public int Points { get; init; }
    public int Games { get; init; }
    public double Rating { get; init; }
    public int[] Places { get; init; } = [0, 0, 0, 0];
}

public sealed class TableRow
{
    public required string TableId { get; init; }
    public required string Rule { get; init; }
    public int RuleVersion { get; init; }
    public required string OptionsJson { get; init; }
    public required string Stage { get; init; }
    public bool Ranked { get; init; }
    public required string OriginLobby { get; init; }
    public int ReservationType { get; init; }
    public required string TableKind { get; init; }
    public int PlayerCount { get; init; }
    public bool Settled { get; init; }
}

public sealed class SeatRow
{
    public required string TableId { get; init; }
    public int Seat { get; init; }
    public string? PlayerId { get; init; }
    public required string OccupantKind { get; init; }
    public required string DisplayName { get; init; }
}

public sealed class TableEventRow
{
    public required string TableId { get; init; }
    public int Seq { get; init; }
    public required string Kind { get; init; }
    public int? Seat { get; init; }
    public string? ActionKind { get; init; }
    public string? ActionTilesJson { get; init; }
    public string? WallJson { get; init; }
}

public sealed class CheckpointRow
{
    public required string TableId { get; init; }
    public int CommandSeq { get; init; }
    public required string Stage { get; init; }
    public required string RemainingJson { get; init; }
    public required string ElapsedJson { get; init; }
    public required string ReserveJson { get; init; }
}

public sealed class ResultRow
{
    public required string TableId { get; init; }
    public int Seat { get; init; }
    public string? PlayerId { get; init; }
    public int Place { get; init; }
    public int Score { get; init; }
}

public sealed class PaifuIndexRow
{
    public required string TableId { get; init; }
    public required string Format { get; init; }
    public required string RelativePath { get; init; }
    public string? Sha256 { get; init; }
    public long? ByteLength { get; init; }
}

public sealed class StoreSnapshot
{
    public int SchemaVersion { get; init; }
    public required IReadOnlyList<string> Tables { get; init; }
    public required IReadOnlyDictionary<string, long> RowCounts { get; init; }
}
