namespace Checkme.Gateway.Accounts;

/// <summary>
/// How many sign-ins, and how many new accounts among them, one address has in an hour (accounts-v1.md, "Limits"). Kept in
/// memory only, because addresses are not stored: a restart begins anew.
/// </summary>
internal sealed class SignInLimits(AccountsSettings settings, TimeProvider clock)
{
    private readonly HourlyLimit _signIns = new(settings.SignInsPerHour, clock);
    private readonly HourlyLimit _newAccounts = new(settings.NewAccountsPerHour, clock);

    /// <summary>Counts a sign-in. Null when it may go on, else how long to wait.</summary>
    public TimeSpan? SignIn(string address) => _signIns.Take(address);

    /// <summary>Counts an account that is about to be made. Null when it may be, else how long to wait.</summary>
    public TimeSpan? NewAccount(string address) => _newAccounts.Take(address);

    /// <summary>An hour begins with the first call of an address. No permits: no limit.</summary>
    private sealed class HourlyLimit(int? permits, TimeProvider clock)
    {
        private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
        private readonly Dictionary<string, (DateTimeOffset Began, int Taken)> _hours = [];
        private DateTimeOffset _tidied = clock.GetUtcNow();

        public TimeSpan? Take(string address)
        {
            if (permits is not { } most)
            {
                return null;
            }

            lock (_hours)
            {
                var now = clock.GetUtcNow();
                if (now - _tidied >= Hour)
                {
                    foreach (var (over, _) in _hours.Where(hour => now - hour.Value.Began >= Hour).ToList())
                    {
                        _hours.Remove(over);
                    }

                    _tidied = now;
                }

                if (!_hours.TryGetValue(address, out var hour) || now - hour.Began >= Hour)
                {
                    hour = (now, 0);
                }

                if (hour.Taken >= most)
                {
                    return hour.Began + Hour - now;
                }

                _hours[address] = (hour.Began, hour.Taken + 1);
                return null;
            }
        }
    }
}
