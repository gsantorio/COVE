using System.Text.RegularExpressions;
using Cove.Api.Auth;
using Cove.Data;
using Cove.Data.Pipeline;
using Cove.Domain.Entities;
using Cove.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Hosting;

/// <summary>
/// <c>grant</c>: gives a person or a group from an identity provider a role in a site, or takes it away. The console does the same; this is for scripts, and
/// for an installation that signs in through the provider in its settings file and has no root administrator. Whoever may run commands on the COVE host
/// already holds its database password, so the command asks for no further sign-in. Every change is audited.
/// </summary>
public static partial class GrantCommand
{
    private const string Usage = """
        usage: grant --site CODE [--site-name "NAME"] (--user ID | --group ID) --role ROLE [--provider CODE] [--name "NAME"] [--evidence] [--export] [--approval]
               grant --remove --site CODE (--user ID | --group ID) --role ROLE [--provider CODE]
          --site       the site's short code: small letters, digits and hyphens
          --site-name  creates the site with this name when it does not exist yet
          --user       the "sub" claim your identity provider sends for one person
          --group      one value of the "groups" claim your identity provider sends
          --provider   the provider's code in the console; left out, it is the one in the settings file
          --name       the name shown for it on the People and roles page
          --evidence   may also open source records
          --export     may also create and download reports
          --approval   may also approve what someone else asked for
          --remove     takes the role away again
        """;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$")]
    private static partial Regex SiteCode();

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--evidence" or "--export" or "--approval" or "--remove") flags.Add(arg);
            else if (arg is not ("--site" or "--site-name" or "--user" or "--group" or "--role" or "--provider" or "--name")) return Refuse($"\"{arg}\" is not an option of this command.");
            else if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return Refuse($"{arg} needs a value.");
            else if (!values.TryAdd(arg, args[++i].Trim())) return Refuse($"{arg} is given twice. Run the command once for each.");
        }

        var remove = flags.Contains("--remove");
        var human = Roles.All.Where(r => r != Roles.Machine).ToList();
        if (!values.TryGetValue("--site", out var code)) return Refuse("--site is missing.");
        if (!SiteCode().IsMatch(code)) return Refuse("The site code may hold small letters, digits and hyphens only, 63 characters at most.");
        if (values.ContainsKey("--user") == values.ContainsKey("--group")) return Refuse("Give either --user or --group.");
        if (!values.TryGetValue("--role", out var role) || !human.Contains(role, StringComparer.Ordinal)) return Refuse($"--role must be one of: {string.Join(", ", human)}.");
        var kind = values.ContainsKey("--user") ? "user" : "group";
        var subject = values["--" + kind];
        if (subject.Length > 256) return Refuse($"--{kind} is longer than 256 characters.");
        if (AccessResolver.IsDemo(subject)) return Refuse("Names that start with \"demo:\" belong to the built-in demo accounts.");
        if (values.Any(v => v.Key is "--name" or "--site-name" && v.Value.Length > 200)) return Refuse("A name is 200 characters at most.");

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        var context = scope.ServiceProvider.GetRequiredService<SiteContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var provider = values.GetValueOrDefault("--provider") ?? Account.SettingsProvider;
        if (provider != Account.SettingsProvider)
        {
            // From here on the code as the console has it, whatever letter case it was typed in.
            if (await db.SignInProviders.Where(p => p.Code == provider && p.RemovedAt == null).Select(p => p.Code).FirstOrDefaultAsync(ct) is not { } known) return Refuse($"There is no provider \"{provider}\" in the console.");
            provider = known;
            // What people from it are called in COVE: the provider's code, then its name for them.
            if (kind == "user" && !subject.StartsWith(provider + ":", StringComparison.Ordinal)) subject = $"{provider}:{subject}";
            if (subject.Length > 256) return Refuse("--user is longer than 256 characters.");
        }
        void Record(Site at, string action, string target, object details)
        {
            context.Set(at.Id, "command:grant", "system");
            db.AuditEvents.Add(Audit.Event(context, now, action, action.Split('.')[0], target, null, details));
        }

        var site = await db.Sites.FirstOrDefaultAsync(s => s.Code == code, ct);
        if (site is null)
        {
            if (remove || !values.TryGetValue("--site-name", out var siteName))
            {
                var codes = await db.Sites.Select(s => s.Code).OrderBy(c => c).ToListAsync(ct);
                return Refuse($"There is no site \"{code}\". {(codes.Count == 0 ? "No site exists yet" : "Existing sites: " + string.Join(", ", codes))}.{(remove ? "" : " Add --site-name to create it.")}");
            }
            site = new Site { Code = code, Name = siteName, CreatedAt = now };
            db.Sites.Add(site);
            Record(site, "site.created", code, new { code, name = siteName });
            await db.SaveChangesAsync(ct);
            await scope.ServiceProvider.GetRequiredService<SiteWork>().PrepareAsync(site.Id, "command:grant", "system", now, ct);
        }

        context.Set(site.Id, "command:grant", "system");
        var binding = await CoveDbContext.BindingsOf(db.RoleBindings.Where(b => b.SiteId == site.Id && b.Role == role), provider, kind, subject).FirstOrDefaultAsync(ct);
        var target = $"{role} for {kind} {subject}";
        if (remove)
        {
            if (binding is null) return Refuse($"There is nothing to remove: {kind} \"{subject}\" does not have the role {role} in site \"{code}\".");
            db.RoleBindings.Remove(binding);
            Record(site, "role.removed", target, new { kind, role, subject, provider });
            await db.SaveChangesAsync(ct);
            Console.WriteLine($"grant: removed the role {role} from {kind} \"{subject}\" in site \"{code}\".");
            return 0;
        }

        var added = binding is null;
        if (binding is null)
        {
            binding = new RoleBinding { SiteId = site.Id, Provider = provider, SubjectKind = kind, Subject = subject, Role = role, CreatedAt = now };
            db.RoleBindings.Add(binding);
        }
        // Asking again adds what is new and takes nothing away.
        binding.DisplayName = values.GetValueOrDefault("--name") ?? binding.DisplayName;
        binding.EvidenceEntitlement |= flags.Contains("--evidence");
        binding.ExportEntitlement |= flags.Contains("--export");
        binding.ApprovalEntitlement |= flags.Contains("--approval");
        if (!added && !db.ChangeTracker.HasChanges())
        {
            Console.WriteLine($"grant: nothing to change; {kind} \"{subject}\" already has the role {role} in site \"{code}\".");
            return 0;
        }
        Record(site, added ? "role.granted" : "role.changed", target, new { kind, role, subject, provider, evidence = binding.EvidenceEntitlement, export = binding.ExportEntitlement, approval = binding.ApprovalEntitlement });
        await db.SaveChangesAsync(ct);
        Console.WriteLine($"grant: {kind} \"{subject}\" has the role {role} in site \"{code}\" ({site.Name}).");
        return 0;
    }

    private static int Refuse(string why)
    {
        Console.Error.WriteLine("grant: refused. " + why);
        Console.Error.WriteLine(Usage);
        return 64; // EX_USAGE
    }
}
