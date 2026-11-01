namespace GabineteFlow.Admin.Core.Dtos;

public sealed record OrganizationLeaderView(string UserId, bool Active, int Version);

public sealed record SetLeader(bool Active, int Version);
