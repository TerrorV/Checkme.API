using System.Data.Common;
using System.Globalization;
using Checkme.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// <c>Checkme.Gateway plans</c>: how the operator lists the parties and changes the plan of one (accounts-v1.md,
/// "Plans"). It runs on the machine with the gateway's configuration and works on its database, also while the gateway
/// runs. There is no way to do this over the network.
/// </summary>
public static class PlanCommand
{
    public const string Name = "plans";

    private const int Refused = 1;
    private const int WrongUsage = 2;

    /// <returns>The exit code: 0 when it was done, else nothing was changed.</returns>
    public static async Task<int> RunAsync(
        string[] args, IConfiguration configuration, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (args is not ([] or ["set", _, _]))
        {
            error.WriteLine($"usage: {Name}                          lists the households and their plans");
            error.WriteLine($"       {Name} set <household ID> <plan>  gives one household a plan: {PlanNames.All}");
            return WrongUsage;
        }

        try
        {
            if (AccountsSettings.Read(configuration) is not { } settings)
            {
                error.WriteLine("Accounts are off (Accounts:Enabled): there are no households.");
                return Refused;
            }

            await using var services = new ServiceCollection()
                .AddAccountsSqlite(settings.ConnectionString, settings.DefaultPlan)
                .BuildServiceProvider();
            await using var scope = services.CreateAsyncScope();
            // Upgrading, and creating, is for the gateway: this command must not change a database under a running one.
            if ((await scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Database.GetPendingMigrationsAsync(cancellationToken)).Any())
            {
                error.WriteLine("The accounts database does not exist or is of an older version. Start the gateway of this version first.");
                return Refused;
            }

            var plans = scope.ServiceProvider.GetRequiredService<PlanStore>();
            return args is ["set", var party, var plan]
                ? await SetAsync(plans, party, plan, output, error, cancellationToken)
                : await ListAsync(plans, settings.DefaultPlan, output, cancellationToken);
        }
        catch (Exception e) when (e is InvalidOperationException or DbException)
        {
            error.WriteLine(e.Message);
            return Refused;
        }
    }

    private static async Task<int> ListAsync(PlanStore plans, PartyPlan defaultPlan, TextWriter output, CancellationToken cancellationToken)
    {
        var parties = await plans.ListAsync(cancellationToken);
        output.WriteLine($"{parties.Count} household(s); plan by default: {PlanNames.Of(defaultPlan)}");
        foreach (var party in parties)
        {
            output.WriteLine($"{party.Id}  {Describe(party),-19}  {Printable(party.Name)} (owner: {Printable(string.Join(", ", party.Owners))})");
        }

        return 0;
    }

    private static async Task<int> SetAsync(
        PlanStore plans, string party, string planName, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (PlanNames.Parse(planName) is not { } plan)
        {
            error.WriteLine($"Unknown plan '{Printable(planName)}': it must be {PlanNames.All}. Nothing was changed.");
            return Refused;
        }

        if (!Guid.TryParse(party, out var partyId) || await plans.SetAsync(partyId, plan, cancellationToken) is not { } before)
        {
            error.WriteLine($"There is no household with the ID '{Printable(party)}'. Nothing was changed.");
            return Refused;
        }

        output.WriteLine($"Household {before.Id}, {Printable(before.Name)}: the plan was {Describe(before)} and is now {PlanNames.Of(plan)}.");
        return 0;
    }

    private static string Describe(PartyPlanEntry party) => PlanNames.Of(party.Plan) + (party.IsDefault ? " (default)" : "");

    /// <summary>
    /// People choose these names: nothing in them may steer the operator's terminal or make a line look like another.
    /// </summary>
    private static string Printable(string text) => string.Concat(text.Select(c =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || (char.GetUnicodeCategory(c) is UnicodeCategory.Format && c != '‍') // which joins emoji
            ? '�'
            : c));
}
