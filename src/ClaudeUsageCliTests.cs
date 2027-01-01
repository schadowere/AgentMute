using System;
using System.Collections.Generic;

namespace AIOverseer
{
    /// <summary>Offline regression checks for ClaudeUsageCli (run by --self-test, never starts Claude Code).</summary>
    public static class ClaudeUsageCliTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 29, 11, 40, 0, DateTimeKind.Utc);

        private const string Breakdown = @"\n\nWhat's contributing to your usage?\nLast 24h\n  87%  Start fresh\nCurrent session: 99% used";
        private const string Limits =
            @"You are currently using your subscription\n\n" +
            @"Current session: 26% used \u00b7 2h 8m of 5h \u00b7 resets Dec 29, 2:30pm (UTC)\n" +
            @"Current week (all models): 19.5% used \u00b7 day 3 of 7 \u00b7 resets Jan 3, 2027, 10am (UTC)\n" +
            @"Current week (Sonnet only): 4% used \u00b7 resets Jan 3, 2027, 10am (UTC)";

        public static string Run()
        {
            var errors = new List<string>();
            CheckParser(errors);
            CheckStates(errors);
            CheckInterval(errors);
            CheckChoice(errors);
            return errors.Count == 0
                ? "PASS: Claude Code /usage -> limits + reset times, sign-in / old CLI / unknown format detection, check interval, stale values"
                : "FAIL: Claude Code /usage -> " + string.Join("; ", errors);
        }

        private static string Output(string result, string cost, int turns)
        {
            return "{\"type\":\"result\",\"num_turns\":" + turns + ",\"total_cost_usd\":" + cost + ",\"result\":\"" + result + "\"}";
        }

        private static ClaudeUsageState Classify(string stdOut, out ProviderQuota quota)
        {
            return ClaudeUsageCli.Classify(stdOut, "", false, Now, out quota);
        }

        private static void Expect(List<string> errors, bool ok, string what)
        {
            if (!ok) errors.Add(what);
        }

        private static void CheckParser(List<string> errors)
        {
            ProviderQuota q;
            var state = Classify(Output(Limits + Breakdown, "0", 0), out q);
            Expect(errors, state == ClaudeUsageState.Ok && q != null && q.AllWindows.Count == 3, "limits not read");
            if (q == null || q.Primary == null || q.Secondary == null || q.AllWindows.Count != 3) return;

            Expect(errors, q.Primary.Label == "5h" && q.Primary.UsedPercent == 26 && q.Primary.RemainingPercent == 74, "5h value");
            Expect(errors, q.Secondary.Label == "7d" && q.Secondary.UsedPercent == 19.5, "7d value");
            Expect(errors, q.AllWindows[2].Label == "Sonnet 7d" && q.AllWindows[2].UsedPercent == 4, "model limit");
            Expect(errors, q.Primary.ResetsAtUtc == new DateTime(2026, 12, 29, 14, 30, 0, DateTimeKind.Utc), "5h reset");
            Expect(errors, q.Secondary.ResetsAtUtc == new DateTime(2027, 1, 3, 10, 0, 0, DateTimeKind.Utc), "7d reset");

            Expect(errors, ClaudeUsageCli.ParseResetUtc("resets Jan 1, 12:15am (UTC)", Now) == new DateTime(2027, 1, 1, 0, 15, 0, DateTimeKind.Utc), "year change");
            Expect(errors, ClaudeUsageCli.ParseResetUtc("resets 9am (UTC)", Now) == new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc), "time only");
            Expect(errors, ClaudeUsageCli.ParseResetUtc("resets Dec 29, 3:30pm (Europe/Berlin)", Now) == null, "foreign time zone must not be guessed");
            Expect(errors, ClaudeUsageCli.ParseResetUtc("resets Feb 31, 2027, 9am (UTC)", Now) == null, "impossible date");
            Expect(errors, ClaudeUsageCli.ParseSnapshotUtc("{\"cachedUsageUtilization\":{\"fetchedAtMs\":1798545600500}}") ==
                new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc).AddMilliseconds(500), "snapshot time");
        }

        private static void CheckStates(List<string> errors)
        {
            ProviderQuota q;
            Expect(errors, Classify(Output(@"Estimated cost: $0.0000\nUsage: 0 input", "0", 0), out q) == ClaudeUsageState.Unavailable && q == null, "signed-out output");
            Expect(errors, Classify(Output(@"Session limit: 26% used", "0", 0), out q) == ClaudeUsageState.FormatUnknown && q == null, "changed format");
            Expect(errors, Classify(Output(Limits, "0.02", 1), out q) == ClaudeUsageState.CliTooOld && q == null, "paid model call");
            Expect(errors, Classify("no json", out q) == ClaudeUsageState.Unavailable, "broken output");
            Expect(errors, ClaudeUsageCli.Classify("", "error: unknown option '--tools'", false, Now, out q) == ClaudeUsageState.CliTooOld, "old CLI");
            Expect(errors, ClaudeUsageCli.Classify("", "Timeout", true, Now, out q) == ClaudeUsageState.Timeout, "timeout");

            var signedIn = ClaudeUsageCli.ParseLoginStatus("{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"loginExpiresAt\":\"2027-02-20T08:00:00.000Z\"}");
            var signedOut = ClaudeUsageCli.ParseLoginStatus("{\"loggedIn\":false,\"authMethod\":\"none\",\"loginExpiresAt\":null}");
            var apiKey = ClaudeUsageCli.ParseLoginStatus("{\"loggedIn\":true,\"authMethod\":\"api_key\"}");
            Expect(errors, signedIn.HasPlanLogin && signedIn.ExpiresUtc.HasValue && signedIn.ExpiresUtc.Value.Day == 20, "signed in");
            Expect(errors, signedOut.Known && !signedOut.LoggedIn, "signed out");
            Expect(errors, apiKey.LoggedIn && !apiKey.HasPlanLogin, "API key login");
            Expect(errors, !ClaudeUsageCli.ParseLoginStatus("").Known, "unknown login");
        }

        private static void CheckInterval(List<string> errors)
        {
            var ok = ClaudeUsageState.Ok;
            var failed = ClaudeUsageState.Unavailable;
            DateTime oldLogin = Now.AddDays(-1);
            Expect(errors, ClaudeUsageCli.IsCheckDue(ClaudeUsageState.NotChecked, DateTime.MinValue, oldLogin, false, Now), "first check");
            Expect(errors, !ClaudeUsageCli.IsCheckDue(ok, Now.AddMinutes(-10), oldLogin, false, Now), "background too early");
            Expect(errors, ClaudeUsageCli.IsCheckDue(ok, Now.AddMinutes(-15), oldLogin, false, Now), "background due");
            Expect(errors, ClaudeUsageCli.IsCheckDue(failed, Now.AddMinutes(-5), oldLogin, false, Now), "retry after failure");
            Expect(errors, !ClaudeUsageCli.IsCheckDue(ok, Now.AddSeconds(-20), oldLogin, true, Now), "manual too early");
            Expect(errors, ClaudeUsageCli.IsCheckDue(ok, Now.AddMinutes(-2), oldLogin, true, Now), "manual due");
            Expect(errors, ClaudeUsageCli.IsCheckDue(ClaudeUsageState.NotSignedIn, Now.AddSeconds(-20), Now.AddSeconds(-1), false, Now), "after sign-in");
        }

        private static ProviderQuota Values(double used, DateTime updatedUtc)
        {
            var win = new QuotaWindow { Label = "5h", UsedPercent = used, RemainingPercent = 100 - used };
            return new ProviderQuota { Status = QuotaStatus.Live, SourceTag = "Live", Primary = win, LastUpdatedUtc = updatedUtc };
        }

        private static void CheckChoice(List<string> errors)
        {
            DateTime now = DateTime.UtcNow;
            var good = new ClaudeUsageResult { State = ClaudeUsageState.Ok, Quota = Values(26, now.AddMinutes(-3)) };
            var signedOut = new ClaudeUsageResult { State = ClaudeUsageState.NotSignedIn, Quota = Values(26, now.AddMinutes(-3)) };
            var stale = new ClaudeUsageResult { State = ClaudeUsageState.Stale, Quota = Values(26, now.AddHours(-2)) };

            var a = QuotaService.ChooseClaudeQuota("claude", good, Values(10, now.AddHours(-1)), null, null, true, now);
            Expect(errors, a.Status == QuotaStatus.Live && a.Primary.UsedPercent == 26 && !a.NeedsSignIn && a.Footnote == null, "newest values win");

            var b = QuotaService.ChooseClaudeQuota("claude", signedOut, null, null, null, true, now);
            Expect(errors, b.Status == QuotaStatus.Cached && b.NeedsSignIn && !string.IsNullOrEmpty(b.Footnote), "signed out shows button");

            var c = QuotaService.ChooseClaudeQuota("claude", stale, null, null, null, true, now);
            Expect(errors, c.Status == QuotaStatus.Cached && !c.NeedsSignIn, "old values must not look live or ask for sign-in");

            var d = QuotaService.ChooseClaudeQuota("claude", signedOut, Values(12, now.AddMinutes(-1)), null, null, true, now);
            Expect(errors, d.Status == QuotaStatus.Live && d.Primary.UsedPercent == 12 && !d.NeedsSignIn, "live Desktop values need no sign-in");

            Expect(errors, QuotaService.ChooseClaudeQuota("claude", new ClaudeUsageResult { State = ClaudeUsageState.CliMissing }, null, null, null, true, now) == null, "no values");
        }
    }
}
