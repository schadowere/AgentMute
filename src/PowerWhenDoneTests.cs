using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AIOverseer
{
    /// <summary>Checks the log endings and every rule of "sleep / shut down when agents are done". Never touches the real power state.</summary>
    public static class PowerWhenDoneTests
    {
        private static List<string> _failures;

        public static string Run()
        {
            _failures = new List<string>();
            CheckClaudeEndings();
            CheckCodexEndings();
            CheckAntigravityEndings();
            CheckScannerOnFiles();
            CheckNormalRun();
            CheckNeverFiresTooEarly();
            CheckWakeUpAndCancel();
            return _failures.Count == 0
                ? "PASS: Sleep / shut down when done -> log endings of Claude, Codex, Antigravity, settle time, countdown, cancel, wake-up"
                : "FAIL: Sleep / shut down when done -> " + string.Join(" | ", _failures);
        }

        private static void Expect(string name, object actual, object expected)
        {
            if (!Equals(actual, expected)) _failures.Add(name + ": " + actual + " instead of " + expected);
        }

        // ---- Log endings ----

        private const string ClaudePrompt = "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"fix it\"}}";
        private const string ClaudeDone = "{\"type\":\"assistant\",\"message\":{\"stop_reason\":\"end_turn\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}}";
        private const string ClaudeMeta = "{\"type\":\"system\",\"subtype\":\"stop_hook_summary\"}";
        private const string ClaudeResult = "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t1\",\"content\":\"x\"}]}}";

        private static string ClaudeTool(string name)
        {
            return "{\"type\":\"assistant\",\"message\":{\"stop_reason\":\"tool_use\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"" + name + "\",\"input\":{}}]}}";
        }

        private static void Ending(string name, string provider, AgentTurnState expected, params string[] lines)
        {
            Expect(name, AgentTurnScanner.StateFromLines(provider, lines, false), expected);
        }

        private static void CheckClaudeEndings()
        {
            Ending("claude done", "claude", AgentTurnState.Finished, ClaudePrompt, ClaudeDone, ClaudeMeta);
            Ending("claude prompt sent", "claude", AgentTurnState.Working, ClaudeDone, ClaudePrompt);
            Ending("claude command running", "claude", AgentTurnState.Working, ClaudePrompt, ClaudeTool("Bash"), ClaudeMeta);
            Ending("claude command answered", "claude", AgentTurnState.Working, ClaudeTool("Bash"), ClaudeResult);
            Ending("claude still thinking", "claude", AgentTurnState.Working,
                "{\"type\":\"assistant\",\"message\":{\"stop_reason\":null,\"content\":[{\"type\":\"thinking\",\"thinking\":\"\"}]}}");
            Ending("claude interrupted", "claude", AgentTurnState.Interrupted, ClaudeTool("Bash"), ClaudeResult,
                "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"[Request interrupted by user for tool use]\"}]}}");
            Ending("claude limit", "claude", AgentTurnState.LimitReached, ClaudePrompt,
                "{\"type\":\"assistant\",\"isApiErrorMessage\":true,\"error\":\"rate_limit\",\"message\":{\"stop_reason\":\"stop_sequence\",\"content\":[]}}");
            Ending("claude question", "claude", AgentTurnState.WaitingForUser, ClaudePrompt, ClaudeTool("AskUserQuestion"));
            Ending("claude local command", "claude", AgentTurnState.Finished, ClaudeDone,
                "{\"type\":\"user\",\"message\":{\"content\":\"<local-command-stdout>Set model</local-command-stdout>\"}}");
            Ending("claude subagent in main log", "claude", AgentTurnState.Finished, ClaudeDone,
                "{\"type\":\"assistant\",\"isSidechain\":true,\"message\":{\"stop_reason\":\"tool_use\",\"content\":[]}}");
            Ending("claude half-written line", "claude", AgentTurnState.Working, ClaudeDone, ClaudePrompt, "{\"type\":\"assistant\",\"mess");
            Ending("claude empty", "claude", AgentTurnState.Unknown, ClaudeMeta, "");
            Expect("claude handback", AgentTurnScanner.StateFromLines("claude", new[] { ClaudeTool("SubagentHandback"), ClaudeResult }, true), AgentTurnState.Finished);
        }

        private static string CodexEvent(string kind)
        {
            return "{\"type\":\"event_msg\",\"payload\":{\"type\":\"" + kind + "\"}}";
        }

        private static void CheckCodexEndings()
        {
            const string call = "{\"type\":\"response_item\",\"payload\":{\"type\":\"custom_tool_call\"}}";
            Ending("codex done", "codex", AgentTurnState.Finished, CodexEvent("task_started"), call, CodexEvent("token_count"), CodexEvent("task_complete"));
            Ending("codex next turn", "codex", AgentTurnState.Working, CodexEvent("task_complete"), CodexEvent("task_started"), CodexEvent("token_count"));
            Ending("codex long turn", "codex", AgentTurnState.Working, call, CodexEvent("token_count"));
            Ending("codex interrupted", "codex", AgentTurnState.Interrupted, CodexEvent("task_started"), call, CodexEvent("turn_aborted"));
            Ending("codex limit", "codex", AgentTurnState.LimitReached, CodexEvent("task_started"),
                "{\"type\":\"event_msg\",\"payload\":{\"type\":\"error\",\"codex_error_info\":\"usage_limit_exceeded\"}}");
            Ending("codex no turn", "codex", AgentTurnState.Unknown, "{\"type\":\"session_meta\",\"payload\":{}}", CodexEvent("thread_settings_applied"));
        }

        private static string Step(string type, string status, string toolCalls)
        {
            return "{\"type\":\"" + type + "\",\"status\":\"" + status + "\",\"tool_calls\":" + toolCalls + "}";
        }

        private static void CheckAntigravityEndings()
        {
            Ending("agy done", "antigravity", AgentTurnState.Finished, Step("GENERIC", "DONE", "null"), Step("PLANNER_RESPONSE", "DONE", "[]"));
            Ending("agy tool call", "antigravity", AgentTurnState.Working, Step("PLANNER_RESPONSE", "DONE", "[{\"name\":\"run\"}]"));
            Ending("agy tool done", "antigravity", AgentTurnState.Working, Step("PLANNER_RESPONSE", "DONE", "[{\"name\":\"run\"}]"), Step("GENERIC", "DONE", "null"));
            Ending("agy answering", "antigravity", AgentTurnState.Working, Step("PLANNER_RESPONSE", "RUNNING", "null"));
            Ending("agy cancelled", "antigravity", AgentTurnState.Interrupted, Step("GENERIC", "CANCELED", "null"));
        }

        private static void CheckScannerOnFiles()
        {
            string root = AgentTurnScanner.LongPath(Path.Combine(Path.GetTempPath(), "aioverseer-power-" + Guid.NewGuid().ToString("N")));
            try
            {
                string claude = Path.Combine(root, "claude");
                string subagents = Path.Combine(claude, @"p\s1\subagents", new string('d', 120), new string('e', 120)); // over 260 characters
                string agy = Path.Combine(root, "agy");
                string agyLogs = Path.Combine(agy, @"c1\.system_generated\logs");
                Directory.CreateDirectory(subagents);
                Directory.CreateDirectory(agyLogs);
                Directory.CreateDirectory(Path.Combine(agy, "c2"));
                string main = Path.Combine(claude, @"p\s1.jsonl");
                string sub = Path.Combine(subagents, "agent-1.jsonl");
                DateTime now = DateTime.UtcNow;

                // The last entry of interest sits above half a megabyte of bookkeeping
                File.WriteAllText(main, ClaudePrompt + "\n" + ClaudeTool("Bash") + "\n{\"type\":\"cost-state\",\"x\":\"" + new string('a', 600 * 1024) + "\"}\n", new UTF8Encoding(false));
                File.WriteAllText(sub, ClaudeTool("Bash") + "\n");
                File.WriteAllText(Path.Combine(agyLogs, "transcript.jsonl"), Step("PLANNER_RESPONSE", "DONE", "null") + "\n");

                var scanner = new AgentTurnScanner(claude, Path.Combine(root, "missing"), agy);
                var scan = scanner.Scan(now);
                Expect("scan ok", scan.Ok, true);
                Expect("scan working", scan.WorkingCount, 2);
                Expect("scan agy", scan.NewestState("antigravity"), AgentTurnState.Finished);

                // While the agent keeps its log open
                using (var open = new FileStream(main, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    byte[] more = Encoding.UTF8.GetBytes(ClaudeResult + "\n" + ClaudeDone + "\n");
                    open.Write(more, 0, more.Length);
                    open.Flush(true);
                    Expect("scan main done", scanner.Scan(now).NewestState("claude"), AgentTurnState.Finished);
                }

                // Silent for too long: closed or crashed agents must not keep the PC on forever
                File.SetLastWriteTimeUtc(sub, now.AddMinutes(-(AgentTurnScanner.SubagentMaxSilenceMinutes + 1)));
                Expect("scan dead subagent", scanner.Scan(now).WorkingCount, 0);
                File.WriteAllText(main, ClaudePrompt + "\n");
                File.SetLastWriteTimeUtc(main, now.AddMinutes(-29));
                Expect("scan quiet but open", scanner.Scan(now).WorkingCount, 1);
                File.SetLastWriteTimeUtc(main, now.AddMinutes(-31));
                Expect("scan dead session", scanner.Scan(now).WorkingCount, 0);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
        }

        // ---- Rules, with a made-up clock ----

        private class Sim
        {
            public readonly PowerWhenDoneEngine Engine = new PowerWhenDoneEngine();
            public double Now = 1000;
            public int Fired;
            public int Started;
            public int Cancelled;
            public double FiredAt;

            public Sim(PowerWhenDoneAction action)
            {
                Engine.Arm(action, Now);
            }

            public void Run(double seconds, PowerWhenDoneSample sample)
            {
                double end = Now + seconds;
                while (Now < end)
                {
                    Now += Engine.Phase == PowerWhenDonePhase.Countdown ? 1 : 5;
                    Step(sample);
                }
            }

            public void Step(PowerWhenDoneSample sample)
            {
                switch (Engine.Step(sample, Now))
                {
                    case PowerWhenDoneEvent.CountdownStarted: Started++; break;
                    case PowerWhenDoneEvent.CountdownCancelled: Cancelled++; break;
                    case PowerWhenDoneEvent.Fire: Fired++; FiredAt = Now; break;
                }
            }
        }

        private static PowerWhenDoneSample Sample(int working, bool commandBusy, bool otherApp)
        {
            return new PowerWhenDoneSample { ScanOk = true, WorkingSessions = working, BackgroundBusy = commandBusy, OtherAppWorking = otherApp };
        }

        private static readonly PowerWhenDoneSample Idle = Sample(0, false, false);
        private static readonly PowerWhenDoneSample Busy = Sample(1, false, false);

        private static void CheckNormalRun()
        {
            var sim = new Sim(PowerWhenDoneAction.Shutdown);
            sim.Run(600, Busy);
            double lastWork = sim.Now;
            Expect("phase working", sim.Engine.Phase, PowerWhenDonePhase.Working);
            sim.Run(50, Idle);
            Expect("phase settling", sim.Engine.Phase, PowerWhenDonePhase.Settling);
            sim.Run(20, Idle);
            Expect("countdown started", sim.Started, 1);
            Expect("nothing before countdown ends", sim.Fired, 0);
            sim.Run(600, Idle);
            Expect("fires exactly once", sim.Fired, 1);
            Expect("fires after settle and countdown", sim.FiredAt - lastWork >= 120 && sim.FiredAt - lastWork <= 130, true);
            Expect("off afterwards", sim.Engine.IsArmed, false);
            sim.Run(60, Busy);
            sim.Run(600, Idle);
            Expect("stays off", sim.Fired, 1);
        }

        private static void CheckNeverFiresTooEarly()
        {
            var sim = new Sim(PowerWhenDoneAction.Sleep);
            sim.Run(7200, Idle);
            Expect("no agent ever worked", sim.Started + sim.Fired, 0);
            Expect("phase waiting", sim.Engine.Phase, PowerWhenDonePhase.WaitingForStart);

            sim = new Sim(PowerWhenDoneAction.Shutdown);
            sim.Run(60, Busy);
            sim.Run(7200, Sample(0, true, false));
            Expect("background command keeps PC on", sim.Started + sim.Fired, 0);

            sim = new Sim(PowerWhenDoneAction.Shutdown);
            sim.Run(60, Busy);
            sim.Run(7200, new PowerWhenDoneSample());
            Expect("unreadable logs keep PC on", sim.Started + sim.Fired, 0);

            // Agent goes on during the countdown
            sim = new Sim(PowerWhenDoneAction.Shutdown);
            sim.Run(60, Busy);
            sim.Run(100, Idle);
            sim.Run(30, Busy);
            Expect("countdown cancelled by new work", sim.Cancelled, 1);
            Expect("still armed", sim.Engine.IsArmed && sim.Fired == 0, true);
            sim.Run(600, Idle);
            Expect("fires later", sim.Fired, 1);

            sim = new Sim(PowerWhenDoneAction.Sleep);
            sim.Run(60, Sample(0, false, true));
            sim.Run(290, Idle);
            Expect("other app waits longer", sim.Started, 0);
            sim.Run(200, Idle);
            Expect("other app fires", sim.Fired, 1);
        }

        private static void CheckWakeUpAndCancel()
        {
            // Lid closed during the countdown, opened hours later
            var sim = new Sim(PowerWhenDoneAction.Shutdown);
            sim.Run(60, Busy);
            sim.Run(90, Idle);
            Expect("in countdown", sim.Engine.Phase, PowerWhenDonePhase.Countdown);
            sim.Now += 4 * 3600;
            sim.Step(Idle);
            Expect("does not fire right after waking up", sim.Fired, 0);
            Expect("countdown gone after waking up", sim.Cancelled, 1);
            sim.Run(600, Idle);
            Expect("new countdown after waking up", sim.Started == 2 && sim.Fired == 1, true);

            sim = new Sim(PowerWhenDoneAction.Shutdown);
            sim.Run(60, Busy);
            sim.Run(90, Idle);
            sim.Engine.Disarm();
            sim.Run(3600, Idle);
            Expect("cancel is final", sim.Fired, 0);
            Expect("phase off", sim.Engine.Phase, PowerWhenDonePhase.Off);

            // Switched on again: old work does not count
            sim.Engine.Arm(PowerWhenDoneAction.Sleep, sim.Now);
            sim.Run(3600, Idle);
            Expect("old work does not count", sim.Started, 1);
        }
    }
}
