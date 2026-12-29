using System.Net;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

/// <summary>Platform-wide backup schedule and encryption, edited in the Admin panel and read by the
/// backup agent on the server. Holds no secrets: archives are encrypted to the owner's public age keys,
/// and the agent publishes only its SSH public key.</summary>
public sealed partial class BackupPolicy
{
    public static readonly Guid SingletonId = new("6f1d2a8e-4b4c-4f0e-9d1a-0c2b6a7e5b01");

    private BackupPolicy() { }

    public BackupPolicy(DateTimeOffset now)
    {
        Id = SingletonId;
        UpdatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public bool Enabled { get; private set; } = true;
    public TimeOnly DailyAt { get; private set; } = new(3, 0);
    public string TimeZone { get; private set; } = "Europe/Lisbon";
    public int LocalRetentionDays { get; private set; } = 30;
    public int RemoteRetentionDays { get; private set; } = 90;
    public int RestoreTestIntervalDays { get; private set; } = 7;

    /// <summary>age public keys (age1…), one per line. Required for any off-site copy.</summary>
    public string EncryptionRecipients { get; private set; } = "";

    public string? AgentPublicKey { get; private set; }
    public DateTimeOffset? AgentSeenAt { get; private set; }
    public string UpdatedBy { get; private set; } = "";
    public DateTimeOffset UpdatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public IReadOnlyList<string> Recipients =>
        EncryptionRecipients.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );

    public void Update(
        bool enabled,
        TimeOnly dailyAt,
        string timeZone,
        int localRetentionDays,
        int remoteRetentionDays,
        int restoreTestIntervalDays,
        string? recipients,
        string actor,
        DateTimeOffset now
    )
    {
        if (localRetentionDays is < 1 or > 365)
        {
            throw new AdminDomainException("Retenção local: indique entre 1 e 365 dias.");
        }

        if (remoteRetentionDays is < 1 or > 3650)
        {
            throw new AdminDomainException("Retenção remota: indique entre 1 e 3650 dias.");
        }

        if (restoreTestIntervalDays is < 0 or > 90)
        {
            throw new AdminDomainException("Teste de restauro: indique entre 0 (desligado) e 90 dias.");
        }

        var keys = (recipients ?? "")
            .Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (keys.Length > 10)
        {
            throw new AdminDomainException("Chaves de cifra: máximo de 10.");
        }

        foreach (var key in keys)
        {
            if (!AgeRecipient().IsMatch(key))
            {
                throw new AdminDomainException(
                    "Chave de cifra inválida: use a chave pública age (age1…), nunca a privada (AGE-SECRET-KEY…)."
                );
            }
        }

        Enabled = enabled;
        DailyAt = new TimeOnly(dailyAt.Hour, dailyAt.Minute);
        TimeZone = CommercialRules.TimeZone(timeZone);
        LocalRetentionDays = localRetentionDays;
        RemoteRetentionDays = remoteRetentionDays;
        RestoreTestIntervalDays = restoreTestIntervalDays;
        EncryptionRecipients = string.Join('\n', keys);
        UpdatedBy = CommercialRules.Text(actor, 256, "Operador");
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    [GeneratedRegex("^age1[02-9ac-hj-np-z]{58}$")]
    private static partial Regex AgeRecipient();
}

/// <summary>SFTP target for encrypted archives. The host key is pinned: uploads only happen after the
/// administrator confirms the key observed by the agent (or pastes it), never on first contact.</summary>
public sealed partial class BackupDestination
{
    private BackupDestination() { }

    public BackupDestination(
        Guid id,
        string name,
        string host,
        int port,
        string username,
        string remoteDirectory,
        string? hostKey,
        DateTimeOffset now
    )
    {
        Id = CommercialRules.Identifier(id, "Destino de backup");
        CreatedAt = now.ToUniversalTime();
        Change(name, host, port, username, remoteDirectory, hostKey);
        Version = 1;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string Host { get; private set; } = "";
    public int Port { get; private set; } = 22;
    public string Username { get; private set; } = "";
    public string RemoteDirectory { get; private set; } = "";

    /// <summary>Pinned server key, "type base64" as in known_hosts. Null until trusted.</summary>
    public string? HostKey { get; private set; }

    /// <summary>Key reported by the agent on the last test; shown to the administrator for confirmation.</summary>
    public string? ObservedHostKey { get; private set; }

    public bool Active { get; private set; } = true;
    public DateTimeOffset? TestRequestedAt { get; private set; }
    public DateTimeOffset? LastTestAt { get; private set; }
    public bool? LastTestSucceeded { get; private set; }
    public string? LastTestMessage { get; private set; }
    public DateTimeOffset? LastUploadAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public void Change(
        string name,
        string host,
        int port,
        string username,
        string remoteDirectory,
        string? hostKey
    )
    {
        var validHost = ValidHost(host);
        if (port is < 1 or > 65535)
        {
            throw new AdminDomainException("Porta: indique entre 1 e 65535.");
        }

        var user = username?.Trim() ?? "";
        if (!User().IsMatch(user))
        {
            throw new AdminDomainException(
                "Utilizador SSH inválido: letras minúsculas, números, '.', '_' ou '-', até 32 caracteres."
            );
        }

        var directory = remoteDirectory?.Trim() ?? "";
        if (!Directory().IsMatch(directory) || directory.Split('/').Contains(".."))
        {
            throw new AdminDomainException(
                "Pasta remota inválida: caminho absoluto (ex.: /backups/gabineteflow) só com letras, números, '.', '_', '-' e '/'."
            );
        }

        var key = NormalizeHostKey(hostKey);
        if (Host != validHost || Port != port)
        {
            ObservedHostKey = null;
        }

        Name = CommercialRules.Text(name, 100, "Nome do destino");
        Host = validHost;
        Port = port;
        Username = user;
        RemoteDirectory = directory.TrimEnd('/');
        HostKey = key;
        Version++;
    }

    public void TrustObservedHostKey()
    {
        HostKey =
            ObservedHostKey
            ?? throw new AdminDomainException(
                "Ainda não há chave observada: execute primeiro um teste de ligação."
            );
        Version++;
    }

    public void RequestTest(DateTimeOffset now)
    {
        if (!Active)
        {
            throw new AdminDomainException("O destino está desativado.");
        }

        TestRequestedAt = now.ToUniversalTime();
    }

    public void Deactivate()
    {
        Active = false;
        Version++;
    }

    public void Activate()
    {
        Active = true;
        Version++;
    }

    /// <summary>OpenSSH-style fingerprint ("SHA256:…"), as printed by ssh-keygen -lf, for visual comparison.</summary>
    public static string? Fingerprint(string? key)
    {
        var data = key?.Split(' ') is [_, var encoded, ..] ? encoded : null;
        if (data is null)
        {
            return null;
        }

        try
        {
            var hash = System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(data));
            return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string? NormalizeHostKey(string? value)
    {
        var parts = (value ?? "").Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        if (parts.Length == 0)
        {
            return null;
        }

        // Accept a full known_hosts / ssh-keyscan line ("host type key") or "type key [comment]".
        var start = Array.FindIndex(parts, p => KeyType().IsMatch(p));
        if (start < 0 || start + 1 >= parts.Length || !KeyData().IsMatch(parts[start + 1]))
        {
            throw new AdminDomainException(
                "Chave do servidor inválida: cole a linha de ssh-keyscan ou o conteúdo de ssh_host_ed25519_key.pub."
            );
        }

        return parts[start] + " " + parts[start + 1];
    }

    private static string ValidHost(string? host)
    {
        var value = host?.Trim().ToLowerInvariant() ?? "";
        if (IPAddress.TryParse(value, out var address) && !value.Contains('%'))
        {
            return address.ToString();
        }

        if (value.Length <= 253 && HostName().IsMatch(value))
        {
            return value;
        }

        throw new AdminDomainException(
            "Servidor inválido: indique um IP (IPv4/IPv6) ou nome DNS, sem utilizador, porta ou protocolo."
        );
    }

    [GeneratedRegex(
        "^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$"
    )]
    private static partial Regex HostName();

    [GeneratedRegex("^[a-z_][a-z0-9_.-]{0,31}$")]
    private static partial Regex User();

    [GeneratedRegex("^/[A-Za-z0-9._/-]{0,250}$")]
    private static partial Regex Directory();

    [GeneratedRegex("^(ssh-ed25519|ecdsa-sha2-nistp256|ecdsa-sha2-nistp384|ecdsa-sha2-nistp521|ssh-rsa)$")]
    private static partial Regex KeyType();

    [GeneratedRegex("^[A-Za-z0-9+/]{40,2000}={0,2}$")]
    private static partial Regex KeyData();
}

public enum BackupRunStatus
{
    Requested,
    Running,
    Succeeded,
    PartiallySucceeded,
    Failed,
}

/// <summary>One backup execution, requested from the panel (Manual) or by the agent's schedule.
/// Written by the agent; the panel only creates Manual requests.</summary>
public sealed class BackupRun
{
    private BackupRun() { }

    public static BackupRun Request(string actor, DateTimeOffset now)
    {
        return new BackupRun
        {
            Id = Guid.NewGuid(),
            Trigger = "Manual",
            RequestedBy = CommercialRules.Text(actor, 256, "Operador"),
            RequestedAt = now.ToUniversalTime(),
            Status = BackupRunStatus.Requested,
        };
    }

    public Guid Id { get; private set; }
    public string Trigger { get; private set; } = "Manual";
    public string RequestedBy { get; private set; } = "";
    public BackupRunStatus Status { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? ArchiveName { get; private set; }
    public long? SizeBytes { get; private set; }
    public string? Sha256 { get; private set; }
    public bool Encrypted { get; private set; }
    public bool? RestoreVerified { get; private set; }
    public string? DestinationResults { get; private set; }
    public string? Message { get; private set; }
}
