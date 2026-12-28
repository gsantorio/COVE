namespace Cove.Domain.Entities;

/// <summary>
/// A person who can sign in, in the whole installation: roles are given per site by <see cref="RoleBinding"/>. Anything that would help to
/// sign in as this person is in <see cref="AccountSecret"/>. A statement that works in a site cannot reach either; it has <see cref="AccountName"/>.
/// </summary>
public sealed class Account : Entity
{
    public const string Local = "local", External = "external";
    /// <summary>The provider code of accounts whose password COVE keeps itself, and of their role bindings.</summary>
    public const string OwnProvider = "cove";
    /// <summary>
    /// The provider set in the settings file. Everything COVE 0.2.0 knew belongs to it, and so do the sample accounts and programs,
    /// because a role binding of 0.2.0 names no provider.
    /// </summary>
    public const string SettingsProvider = "settings";
    /// <summary>What the subjects of COVE's own accounts start with. No provider may send one that does.</summary>
    public const string SubjectPrefix = "account:";

    /// <summary>local or external.</summary>
    public required string Kind { get; set; }
    /// <summary>Only for a local account. Letter case does not matter.</summary>
    public string? Username { get; set; }
    /// <summary>The code of the provider this person signs in through.</summary>
    public required string Provider { get; set; }
    /// <summary>The one name for this person in role bindings, the audit trail and everything else that records who did it. It never changes and is never used again.</summary>
    public required string Subject { get; set; }
    public required string DisplayName { get; set; }
    public string? Email { get; set; }
    /// <summary>Exactly one account, made at first launch. Every role in every site.</summary>
    public bool IsRoot { get; set; }
    /// <summary>May manage accounts, providers, the sign-in policy and sites. Set by root only.</summary>
    public bool IsInstanceAdministrator { get; set; }
    public bool Disabled { get; set; }
    /// <summary>
    /// A session carries it and ends when it changes. Saving an account that was read with an older one fails, so of two changes at the same moment, such as
    /// a new password and an administrator's reset, the later one does not undo the earlier one.
    /// </summary>
    public Guid SessionStamp { get; set; } = Guid.NewGuid();
    /// <summary>The groups the provider sent at the last sign-in: a JSON list of texts.</summary>
    public string? GroupsJson { get; set; }
    public string? PreferencesJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSignInAt { get; set; }

    public static string SubjectOf(Guid id) => SubjectPrefix + id.ToString("N");
}

/// <summary>What the pages, reports and jobs of a site may know of an account: who it is. A view, so it can only be read.</summary>
public sealed class AccountName
{
    public Guid Id { get; init; }
    public required string Subject { get; init; }
    public required string DisplayName { get; init; }
    public string? Username { get; init; }
    public bool Disabled { get; init; }
    public DateTimeOffset? LastSignInAt { get; init; }
}

/// <summary>A session that its person ended. Kept until the session would have ended by itself, so that a copy of its cookie opens nothing.</summary>
public sealed class EndedSession
{
    public Guid Id { get; set; }
    public DateTimeOffset Until { get; set; }
}

/// <summary>What a local account signs in with. No route returns any of it. Out of reach while a site is in scope (InstanceSql).</summary>
public sealed class AccountSecret
{
    public Guid AccountId { get; set; }
    /// <summary>See Passwords: a versioned PBKDF2 text.</summary>
    public required string PasswordHash { get; set; }
    /// <summary>Set while the password is one COVE made: the person must choose their own, and before this time.</summary>
    public DateTimeOffset? TemporaryUntil { get; set; }
    /// <summary>The authenticator secret, encrypted with the server's key ring for this account. Null: two-step is off.</summary>
    public string? TwoStepSecret { get; set; }
    /// <summary>A secret that was handed out and not confirmed with a code yet.</summary>
    public string? TwoStepPending { get; set; }
    /// <summary>The 30-second step of the last code that was accepted. That one and older ones are refused from then on.</summary>
    public long TwoStepLastStep { get; set; }
    /// <summary>SHA-256 of each recovery code that was not used yet, separated by spaces.</summary>
    public string RecoveryCodes { get; set; } = "";
}

/// <summary>Failed attempts at one door: a username (an account or not), a known browser, an account's second step, or a network address, where every attempt counts and WaitUntil ends its minute.</summary>
public sealed class SignInWait
{
    public required string Key { get; set; }
    public Guid? AccountId { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset? WaitUntil { get; set; }
    public DateTimeOffset LastAt { get; set; }
}

/// <summary>An API or worker process of this installation, on whichever machine. Written about once a minute; one not seen for three minutes is gone.</summary>
public sealed class RunningProcess
{
    public Guid Id { get; set; }
    public required string Machine { get; set; }
    /// <summary>"api" or "worker".</summary>
    public required string Role { get; set; }
    public required string Version { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>One row: what holds for the whole installation.</summary>
public sealed class InstanceState
{
    public const int Only = 1;
    public int Id { get; set; } = Only;
    /// <summary>SHA-256 of the one-time setup code. Null: none was asked for, or it is used up.</summary>
    public string? SetupCodeHash { get; set; }
    public bool PasswordSignIn { get; set; } = true;
    public bool RequireTwoStep { get; set; }
    /// <summary>The certificate COVE answers with. Null: the one from the installer's file.</summary>
    public Guid? ServerCertificateId { get; set; }
    /// <summary>The one before it, for the way back. Null: the installer's file.</summary>
    public Guid? PreviousServerCertificateId { get; set; }
    /// <summary>Changes with every change of the certificate in use or of the trusted authorities, so that each replica sees it.</summary>
    public Guid CertificatesVersion { get; set; }
    /// <summary>When the last backup was complete, written by the backup tool when files are kept in the database. With a folder or a bucket it is a marker file there.</summary>
    public DateTimeOffset? LastBackupAt { get; set; }
}

/// <summary>An OpenID Connect provider set up in the console. The one from the settings file is not in this table.</summary>
public sealed class SignInProvider : Entity
{
    /// <summary>Part of the redirect address and of the subjects of its people, so it never changes and is not used again after a removal.</summary>
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string Preset { get; set; }
    public required string Issuer { get; set; }
    public required string ClientId { get; set; }
    /// <summary>Encrypted with the server's key ring for this provider. No route returns it.</summary>
    public string? ClientSecret { get; set; }
    /// <summary>Separated by spaces.</summary>
    public required string Scopes { get; set; }
    public string? GroupsClaim { get; set; }
    public required string NameClaim { get; set; }
    public required string EmailClaim { get; set; }
    /// <summary>The only value of the claim "hd" that is let in. Null: everyone the provider lets in.</summary>
    public string? HostedDomain { get; set; }
    public bool Enabled { get; set; }
    /// <summary>Changes with every change of the row, so that each replica sees it at the next sign-in.</summary>
    public Guid Version { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}
