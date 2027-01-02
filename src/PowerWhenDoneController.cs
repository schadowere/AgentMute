using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIOverseer
{
    /// <summary>
    /// Runs "sleep / shut down when agents are done": looks at the agents every few seconds, shows the countdown and then acts.
    /// Lives on the UI thread. Everything that touches the outside is passed in, so the whole flow can be tested.
    /// </summary>
    public class PowerWhenDoneController : IDisposable
    {
        private const int PollMs = 5000;
        private const int CountdownPollMs = 1000;

        private readonly PowerWhenDoneEngine _engine = new PowerWhenDoneEngine();
        private readonly Timer _timer;
        private readonly Action<Action> _runOnUi;
        private readonly Func<AgentTurnScan> _scan;
        private readonly Func<bool> _commandsBusy;
        private readonly Func<bool> _otherAppWorking;
        private readonly Func<PowerWhenDoneAction, string> _act;
        private readonly Func<double> _clock;
        private readonly HashSet<string> _seenProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private AgentTurnScan _lastScan = new AgentTurnScan();
        private PowerWhenDoneSample _lastSample = new PowerWhenDoneSample();
        private PowerCountdownForm _countdown;
        private bool _scanInFlight;
        private int _generation;
        private bool _disposed;

        /// <summary>Something to show changed.</summary>
        public event Action Changed;
        /// <summary>Title and reason.</summary>
        public event Action<string, string> Failed;

        /// <param name="scan">Called on a background thread, like commandsBusy. Never two at a time.</param>
        /// <param name="act">Puts the PC to sleep or shuts it down. Returns null when it worked.</param>
        public PowerWhenDoneController(Action<Action> runOnUi, Func<AgentTurnScan> scan, Func<bool> commandsBusy,
            Func<bool> otherAppWorking, Func<PowerWhenDoneAction, string> act, Func<double> clock)
        {
            _runOnUi = runOnUi;
            _scan = scan;
            _commandsBusy = commandsBusy;
            _otherAppWorking = otherAppWorking;
            _act = act;
            _clock = clock;
            _timer = new Timer { Interval = PollMs };
            _timer.Tick += delegate { Poll(); };
        }

        public static double SystemClock()
        {
            return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        }

        public bool IsArmed { get { return _engine.IsArmed; } }
        public PowerWhenDoneAction Action { get { return _engine.Action; } }

        /// <summary>Works once and is never saved, so a restart of the app or the PC always starts with it off.</summary>
        public void Set(PowerWhenDoneAction action)
        {
            if (_disposed) return;
            _generation++;
            _seenProviders.Clear();
            _lastSample = new PowerWhenDoneSample { ScanOk = true };
            CloseCountdown();
            _timer.Stop();
            _engine.Arm(action, _clock());
            if (_engine.IsArmed)
            {
                _timer.Interval = PollMs;
                _timer.Start();
                Poll();
            }
            RaiseChanged();
        }

        private void Poll()
        {
            if (_disposed || !_engine.IsArmed || _scanInFlight) return;
            _scanInFlight = true;
            int generation = _generation;
            bool otherAppWorking = _otherAppWorking();

            Task.Run(delegate
            {
                AgentTurnScan scan;
                bool busy = false;
                try
                {
                    scan = _scan();
                    busy = _commandsBusy();
                }
                catch (Exception)
                {
                    scan = new AgentTurnScan(); // Ok stays false, which keeps the PC on
                }
                _runOnUi(delegate
                {
                    _scanInFlight = false;
                    if (_disposed) return;
                    if (generation != _generation)
                    {
                        Poll(); // switched in the meantime, so look again for the new setting
                        return;
                    }
                    Apply(scan, new PowerWhenDoneSample
                    {
                        ScanOk = scan.Ok,
                        WorkingSessions = scan.WorkingCount,
                        BackgroundBusy = busy,
                        OtherAppWorking = otherAppWorking
                    });
                });
            });
        }

        private void Apply(AgentTurnScan scan, PowerWhenDoneSample sample)
        {
            _lastScan = scan;
            _lastSample = sample;
            foreach (string id in scan.WorkingProviders()) _seenProviders.Add(id);

            PowerWhenDoneAction action = _engine.Action;
            double now = _clock();
            switch (_engine.Step(sample, now))
            {
                case PowerWhenDoneEvent.CountdownStarted:
                    ShowCountdown(action);
                    _timer.Interval = CountdownPollMs;
                    break;
                case PowerWhenDoneEvent.CountdownCancelled:
                    CloseCountdown();
                    _timer.Interval = PollMs;
                    break;
                case PowerWhenDoneEvent.Fire:
                    Fire(action);
                    return;
            }

            if (_countdown != null) _countdown.SetSecondsLeft(_engine.SecondsLeft(now));
            if (_engine.Phase != PowerWhenDonePhase.WaitingForStart) PowerActions.KeepAwakeForNow();
            RaiseChanged();
        }

        private void Fire(PowerWhenDoneAction action)
        {
            Set(PowerWhenDoneAction.None);
            Task.Run(delegate
            {
                string error = _act(action);
                if (error == null) return;
                _runOnUi(delegate
                {
                    var handler = Failed;
                    if (handler == null) return;
                    handler(action == PowerWhenDoneAction.Shutdown
                        ? L.T("Could not shut down", "Herunterfahren hat nicht geklappt")
                        : L.T("Could not go to sleep", "Schlafen hat nicht geklappt"), error);
                });
            });
        }

        private void ShowCountdown(PowerWhenDoneAction action)
        {
            CloseCountdown();
            _countdown = new PowerCountdownForm(action, DetailsText());
            _countdown.CancelClicked += delegate { Set(PowerWhenDoneAction.None); };
            _countdown.NowClicked += delegate { Fire(action); };
            _countdown.Show();
        }

        private void CloseCountdown()
        {
            var form = _countdown;
            _countdown = null;
            if (form != null) form.Dispose();
        }

        private void RaiseChanged()
        {
            var handler = Changed;
            if (handler != null) handler();
        }

        // ---- Texts ----

        private static string ProviderName(string providerId)
        {
            return providerId == "claude" ? "Claude" : (providerId == "codex" ? "Codex" : "Antigravity");
        }

        private string DetailsText()
        {
            var parts = new List<string>();
            foreach (string id in _seenProviders)
            {
                AgentTurnState state = _lastScan.NewestState(id);
                string word = state == AgentTurnState.Interrupted ? L.T("interrupted", "abgebrochen")
                    : state == AgentTurnState.LimitReached ? L.T("limit reached", "Limit erreicht")
                    : state == AgentTurnState.WaitingForUser ? L.T("waiting for you", "wartet auf dich")
                    : state == AgentTurnState.Finished ? L.T("done", "fertig")
                    : L.T("no longer active", "nicht mehr aktiv");
                parts.Add(ProviderName(id) + ": " + word);
            }
            return string.Join(" · ", parts);
        }

        private string StatusText()
        {
            if (!_lastSample.ScanOk) return L.T("cannot read the logs, PC stays on", "Logs nicht lesbar, PC bleibt an");
            switch (_engine.Phase)
            {
                case PowerWhenDonePhase.WaitingForStart:
                    return L.T("waiting for an agent to start", "wartet, bis ein Agent loslegt");
                case PowerWhenDonePhase.Working:
                    List<string> names = _lastScan.WorkingProviders().Select(delegate(string id) { return ProviderName(id); }).ToList();
                    if (names.Count > 0) return string.Join(", ", names) + L.T(" working", names.Count > 1 ? " arbeiten" : " arbeitet");
                    return _lastSample.BackgroundBusy
                        ? L.T("a command is still running", "ein Befehl läuft noch")
                        : L.T("an app is still active", "eine App ist noch aktiv");
                case PowerWhenDonePhase.Settling:
                    return L.T("all done, checking again", "alle fertig, prüfe kurz nach");
                case PowerWhenDonePhase.Countdown:
                    return L.F("in {0} s", "in {0} s", _engine.SecondsLeft(_clock()));
                default:
                    return "";
            }
        }

        /// <summary>One line for the flyout, empty while it is off.</summary>
        public string BannerText()
        {
            if (!IsArmed) return "";
            return (Action == PowerWhenDoneAction.Shutdown ? L.T("Shutdown", "Herunterfahren") : L.T("Sleep", "Schlafen")) + " · " + StatusText();
        }

        public string TrayText()
        {
            return Action == PowerWhenDoneAction.Shutdown
                ? L.T("PC shuts down when agents are done", "PC fährt herunter, wenn Agenten fertig")
                : L.T("PC sleeps when agents are done", "PC schläft, wenn Agenten fertig");
        }

        public void AddMenuItems(ToolStripItemCollection items)
        {
            AddMenuItem(items, PowerWhenDoneAction.Sleep, L.T("Sleep when agents are done", "PC schlafen legen, wenn Agenten fertig"));
            AddMenuItem(items, PowerWhenDoneAction.Shutdown, L.T("Shut down when agents are done", "PC herunterfahren, wenn Agenten fertig"));
        }

        private void AddMenuItem(ToolStripItemCollection items, PowerWhenDoneAction action, string text)
        {
            bool on = Action == action;
            var item = new ToolStripMenuItem(text) { Checked = on };
            item.Click += delegate { Set(on ? PowerWhenDoneAction.None : action); };
            items.Add(item);
            if (on) items.Add(new ToolStripMenuItem("     " + StatusText()) { Enabled = false });
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Dispose();
            CloseCountdown();
        }
    }
}
