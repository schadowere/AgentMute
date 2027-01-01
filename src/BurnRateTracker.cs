using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace AIOverseer
{
    public class QuotaHistorySample
    {
        public long UtcTicks { get; set; }
        public double Rem5h { get; set; }
        public double Rem7d { get; set; }
    }

    public class BurnRateTracker
    {
        private const int MaxSamplesPerApp = 288;
        private const double MinIntervalMinutes = 3.0;
        private const double MinPercentDelta = 0.5;
        private const double RetentionHours = 24.0;
        private const double BurnLookbackHours = 3.0;
        private const double MinElapsedHoursForBurn = 0.05;
        private const double MinDropForBurn = 0.5;
        private const double ResetJumpThreshold = 5.0;
        private const double MinBurnForEta = 1.0;
        private const double MinBurnForSummary = 1.5;
        private const double ResetWarningMarginMinutes = 2.0;
        private const double RecommenderLowThreshold = 35.0;
        private const double RecommenderGapThreshold = 20.0;
        private const int MaxJsonLength = 4 * 1024 * 1024;

        private readonly object _lock = new object();
        private readonly string _historyFilePath;
        private readonly Dictionary<string, List<QuotaHistorySample>> _history;

        public static string HistoryFilePath
        {
            get { return Path.Combine(ConfigManager.AppDataDirectory, "quota-history.json"); }
        }

        public BurnRateTracker()
            : this(HistoryFilePath)
        {
        }

        private BurnRateTracker(string historyFilePath)
        {
            _historyFilePath = historyFilePath;
            _history = new Dictionary<string, List<QuotaHistorySample>>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(_historyFilePath))
            {
                LoadFromDisk();
            }
        }

        public void RecordSnapshot(string appId, ProviderQuota quota)
        {
            if (string.IsNullOrWhiteSpace(appId) || quota == null || quota.Primary == null)
            {
                return;
            }
            if (quota.Status != QuotaStatus.Live && quota.Status != QuotaStatus.Local)
            {
                return;
            }
            if (!IsFinite(quota.Primary.RemainingPercent))
            {
                return;
            }

            string key = appId.Trim();
            long nowTicks = DateTime.UtcNow.Ticks;
            double rem5h = ClampPercent(quota.Primary.RemainingPercent);
            double rem7d = -1.0;
            if (quota.Secondary != null && IsFinite(quota.Secondary.RemainingPercent))
            {
                rem7d = ClampPercent(quota.Secondary.RemainingPercent);
            }

            long minIntervalTicks = TimeSpan.FromMinutes(MinIntervalMinutes).Ticks;
            long cutoffTicks = SafeSubtractTicks(nowTicks, TimeSpan.FromHours(RetentionHours).Ticks);

            lock (_lock)
            {
                List<QuotaHistorySample> samples;
                if (!_history.TryGetValue(key, out samples) || samples == null)
                {
                    samples = new List<QuotaHistorySample>();
                    _history[key] = samples;
                }

                bool changed = PruneSamplesInPlace(samples, cutoffTicks, nowTicks);

                QuotaHistorySample prev = samples.Count > 0 ? samples[samples.Count - 1] : null;
                bool shouldAppend = false;
                if (prev == null)
                {
                    shouldAppend = true;
                }
                else if (nowTicks >= prev.UtcTicks)
                {
                    if ((nowTicks - prev.UtcTicks) >= minIntervalTicks ||
                        Math.Abs(rem5h - prev.Rem5h) >= MinPercentDelta ||
                        Math.Abs(rem7d - prev.Rem7d) >= MinPercentDelta)
                    {
                        shouldAppend = true;
                    }
                }

                if (shouldAppend)
                {
                    samples.Add(new QuotaHistorySample
                    {
                        UtcTicks = nowTicks,
                        Rem5h = rem5h,
                        Rem7d = rem7d
                    });
                    changed = true;
                }

                if (samples.Count > MaxSamplesPerApp)
                {
                    samples.RemoveRange(0, samples.Count - MaxSamplesPerApp);
                    changed = true;
                }

                if (changed && !string.IsNullOrEmpty(_historyFilePath))
                {
                    SaveToDiskLocked();
                }
            }
        }

        public BurnRateMetrics ComputeMetrics(string appId, ProviderQuota currentQuota)
        {
            if (string.IsNullOrWhiteSpace(appId))
            {
                return new BurnRateMetrics { AppId = "" };
            }

            string key = appId.Trim();
            List<QuotaHistorySample> copy = null;
            lock (_lock)
            {
                List<QuotaHistorySample> samples;
                if (_history.TryGetValue(key, out samples) && samples != null && samples.Count > 0)
                {
                    copy = new List<QuotaHistorySample>(samples.Count);
                    for (int i = 0; i < samples.Count; i++)
                    {
                        QuotaHistorySample s = samples[i];
                        if (s != null)
                        {
                            copy.Add(new QuotaHistorySample
                            {
                                UtcTicks = s.UtcTicks,
                                Rem5h = s.Rem5h,
                                Rem7d = s.Rem7d
                            });
                        }
                    }
                }
            }

            return ComputeMetricsFromSamples(key, copy, currentQuota);
        }

        public SmartRecommendation ComputeRecommendation(List<TrackedAppProfile> apps, Dictionary<string, ProviderQuota> quotas)
        {
            var rec = new SmartRecommendation
            {
                BestAppId = "",
                BestAppName = "",
                BestRemainingPercent = 0.0,
                ShouldWarnSwitch = false,
                BannerText = ""
            };

            if (apps == null || quotas == null || apps.Count == 0 || quotas.Count == 0)
            {
                return rec;
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int eligibleCount = 0;
            string bestId = "";
            string bestName = "";
            string lowestId = "";
            double bestRem = double.MinValue;
            double lowestRem = double.MaxValue;

            for (int i = 0; i < apps.Count; i++)
            {
                TrackedAppProfile app = apps[i];
                if (app == null || string.IsNullOrWhiteSpace(app.Id))
                {
                    continue;
                }

                string id = app.Id.Trim();
                if (!seenIds.Add(id))
                {
                    continue;
                }

                ProviderQuota quota;
                if (!quotas.TryGetValue(app.Id, out quota))
                {
                    if (!quotas.TryGetValue(id, out quota))
                    {
                        continue;
                    }
                }

                if (quota == null || quota.Primary == null)
                {
                    continue;
                }
                if (quota.Status != QuotaStatus.Live && quota.Status != QuotaStatus.Local)
                {
                    continue;
                }
                if (!IsFinite(quota.Primary.RemainingPercent))
                {
                    continue;
                }

                double rem = ClampPercent(quota.Primary.RemainingPercent);
                string displayName = string.IsNullOrWhiteSpace(app.DisplayName) ? id : app.DisplayName.Trim();

                eligibleCount++;
                if (rem > bestRem)
                {
                    bestRem = rem;
                    bestId = id;
                    bestName = displayName;
                }
                if (rem < lowestRem)
                {
                    lowestRem = rem;
                    lowestId = id;
                }
            }

            if (eligibleCount >= 1)
            {
                rec.BestAppId = bestId;
                rec.BestAppName = bestName;
                rec.LowestAppId = lowestId;
                rec.BestRemainingPercent = bestRem;
            }

            if (eligibleCount >= 2 &&
                lowestRem <= RecommenderLowThreshold &&
                bestRem >= lowestRem + RecommenderGapThreshold)
            {
                rec.ShouldWarnSwitch = true;
                string pctStr = Math.Round(bestRem).ToString("0", CultureInfo.InvariantCulture);
                rec.BannerText = L.F("Tip: {0} still has {1}% free", "Tipp: {0} hat noch {1}% frei", bestName, pctStr);
            }

            return rec;
        }

        public static BurnRateMetrics ComputeMetricsFromSamples(
            string appId,
            List<QuotaHistorySample> samples,
            ProviderQuota currentQuota)
        {
            var metrics = new BurnRateMetrics
            {
                AppId = appId ?? "",
                BurnPercentPerHour = 0.0,
                EstimatedMinutesToEmpty = null,
                WillHitLimitBeforeReset = false,
                SummaryText = "",
                SparklinePoints = new List<float>()
            };

            if (currentQuota == null || currentQuota.Primary == null || !IsFinite(currentQuota.Primary.RemainingPercent))
            {
                return metrics;
            }

            DateTime nowUtc = DateTime.UtcNow;
            long nowTicks = nowUtc.Ticks;
            long retentionCutoff = SafeSubtractTicks(nowTicks, TimeSpan.FromHours(RetentionHours).Ticks);
            long futureTolerance = TimeSpan.FromMinutes(1.0).Ticks;
            long maxAllowedTicks = nowTicks <= DateTime.MaxValue.Ticks - futureTolerance
                ? nowTicks + futureTolerance
                : DateTime.MaxValue.Ticks;

            var validSamples = new List<QuotaHistorySample>();
            if (samples != null)
            {
                for (int i = 0; i < samples.Count; i++)
                {
                    QuotaHistorySample s = samples[i];
                    if (s == null) continue;
                    if (s.UtcTicks < retentionCutoff || s.UtcTicks > maxAllowedTicks || s.UtcTicks <= 0) continue;
                    if (!IsFinite(s.Rem5h)) continue;

                    validSamples.Add(new QuotaHistorySample
                    {
                        UtcTicks = s.UtcTicks,
                        Rem5h = ClampPercent(s.Rem5h),
                        Rem7d = IsFinite(s.Rem7d) ? s.Rem7d : -1.0
                    });
                }
            }

            validSamples.Sort(CompareSamplesByTicks);
            metrics.SparklinePoints = BuildSparklinePoints(validSamples);

            double currentRem = ClampPercent(currentQuota.Primary.RemainingPercent);
            long lookbackCutoff = SafeSubtractTicks(nowTicks, TimeSpan.FromHours(BurnLookbackHours).Ticks);

            var recentSamples = new List<QuotaHistorySample>();
            for (int i = 0; i < validSamples.Count; i++)
            {
                if (validSamples[i].UtcTicks >= lookbackCutoff)
                {
                    recentSamples.Add(validSamples[i]);
                }
            }

            bool currentJumpedAfterReset = false;
            if (recentSamples.Count >= 1 && currentRem > recentSamples[recentSamples.Count - 1].Rem5h + ResetJumpThreshold)
            {
                currentJumpedAfterReset = true;
            }

            if (!currentJumpedAfterReset && recentSamples.Count >= 2)
            {
                int postResetStart = 0;
                for (int i = 1; i < recentSamples.Count; i++)
                {
                    if (recentSamples[i].Rem5h > recentSamples[i - 1].Rem5h + ResetJumpThreshold)
                    {
                        postResetStart = i;
                    }
                }

                if (recentSamples.Count - postResetStart >= 2)
                {
                    QuotaHistorySample oldestPostReset = recentSamples[postResetStart];
                    QuotaHistorySample newest = recentSamples[recentSamples.Count - 1];
                    double elapsedHours = (newest.UtcTicks - oldestPostReset.UtcTicks) / (double)TimeSpan.TicksPerHour;
                    double drop = oldestPostReset.Rem5h - newest.Rem5h;

                    if (elapsedHours >= MinElapsedHoursForBurn && drop >= MinDropForBurn)
                    {
                        double burnPerHour = drop / elapsedHours;
                        metrics.BurnPercentPerHour = burnPerHour;

                        if (burnPerHour >= MinBurnForEta && currentRem > 0.0)
                        {
                            double etaMinutes = (currentRem / burnPerHour) * 60.0;
                            if (etaMinutes < int.MaxValue)
                            {
                                int roundedEta = (int)Math.Round(etaMinutes);
                                metrics.EstimatedMinutesToEmpty = roundedEta;

                                if (currentQuota.Primary.ResetsAtUtc.HasValue)
                                {
                                    DateTime resetUtc = currentQuota.Primary.ResetsAtUtc.Value;
                                    if (resetUtc.Kind == DateTimeKind.Local)
                                    {
                                        resetUtc = resetUtc.ToUniversalTime();
                                    }
                                    if (resetUtc.Year >= 2000)
                                    {
                                        double minutesUntilReset = (resetUtc - nowUtc).TotalMinutes;
                                        if (minutesUntilReset > 0.0 && roundedEta < minutesUntilReset - ResetWarningMarginMinutes)
                                        {
                                            metrics.WillHitLimitBeforeReset = true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (metrics.WillHitLimitBeforeReset && metrics.EstimatedMinutesToEmpty.HasValue)
            {
                int displayMinutes = Math.Max(1, metrics.EstimatedMinutesToEmpty.Value);
                metrics.SummaryText = L.F("\u26A0 Empty in ~{0} (before reset)", "\u26A0 Leer in ~{0} (vor Reset)", FormatDurationMinutes(displayMinutes));
            }
            else if (metrics.BurnPercentPerHour >= MinBurnForSummary)
            {
                string rateStr = Math.Round(metrics.BurnPercentPerHour).ToString("0", CultureInfo.InvariantCulture);
                metrics.SummaryText = L.F("Burn ~{0}%/h \u00B7 lasts until reset", "Verbrauch ~{0}%/h \u00B7 reicht bis Reset", rateStr);
            }
            else if (validSamples.Count >= 2)
            {
                metrics.SummaryText = L.T("Usage steady", "Verbrauch stabil");
            }
            else
            {
                metrics.SummaryText = "";
            }

            return metrics;
        }

        private static List<float> BuildSparklinePoints(List<QuotaHistorySample> sortedSamples)
        {
            var points = new List<float>();
            if (sortedSamples == null || sortedSamples.Count < 2)
            {
                return points;
            }

            long startTicks = sortedSamples[0].UtcTicks;
            long endTicks = sortedSamples[sortedSamples.Count - 1].UtcTicks;
            double spanHours = (endTicks - startTicks) / (double)TimeSpan.TicksPerHour;

            int bucketCount;
            if (spanHours > 12.0)
            {
                bucketCount = 24;
            }
            else if (spanHours > 6.0)
            {
                bucketCount = 18;
            }
            else
            {
                bucketCount = 12;
            }

            if (endTicks <= startTicks)
            {
                float firstVal = (float)ClampUnit(sortedSamples[0].Rem5h / 100.0);
                float lastVal = (float)ClampUnit(sortedSamples[sortedSamples.Count - 1].Rem5h / 100.0);
                for (int i = 0; i < bucketCount; i++)
                {
                    double t = i / (double)(bucketCount - 1);
                    points.Add((float)(firstVal + (lastVal - firstVal) * t));
                }
                return points;
            }

            int cursor = 0;
            for (int i = 0; i < bucketCount; i++)
            {
                double t = i / (double)(bucketCount - 1);
                double targetTicks = startTicks + (endTicks - startTicks) * t;

                while (cursor < sortedSamples.Count - 2 && sortedSamples[cursor + 1].UtcTicks < targetTicks)
                {
                    cursor++;
                }

                QuotaHistorySample left = sortedSamples[cursor];
                QuotaHistorySample right = sortedSamples[cursor + 1];
                double rem;
                if (right.UtcTicks <= left.UtcTicks)
                {
                    rem = right.Rem5h;
                }
                else
                {
                    double segT = (targetTicks - left.UtcTicks) / (double)(right.UtcTicks - left.UtcTicks);
                    if (segT < 0.0) segT = 0.0;
                    if (segT > 1.0) segT = 1.0;
                    rem = left.Rem5h + (right.Rem5h - left.Rem5h) * segT;
                }

                points.Add((float)ClampUnit(rem / 100.0));
            }

            return points;
        }

        private void LoadFromDisk()
        {
            Dictionary<string, List<QuotaHistorySample>> loaded =
                TryLoadFile(_historyFilePath) ?? TryLoadFile(_historyFilePath + ".bak");
            if (loaded == null)
            {
                return;
            }

            long nowTicks = DateTime.UtcNow.Ticks;
            long cutoffTicks = SafeSubtractTicks(nowTicks, TimeSpan.FromHours(RetentionHours).Ticks);

            lock (_lock)
            {
                _history.Clear();
                foreach (KeyValuePair<string, List<QuotaHistorySample>> kv in loaded)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                    {
                        continue;
                    }

                    var cleaned = new List<QuotaHistorySample>();
                    for (int i = 0; i < kv.Value.Count; i++)
                    {
                        QuotaHistorySample s = kv.Value[i];
                        if (s == null || s.UtcTicks < cutoffTicks || s.UtcTicks <= 0)
                        {
                            continue;
                        }
                        if (!IsFinite(s.Rem5h))
                        {
                            continue;
                        }

                        cleaned.Add(new QuotaHistorySample
                        {
                            UtcTicks = s.UtcTicks,
                            Rem5h = ClampPercent(s.Rem5h),
                            Rem7d = IsFinite(s.Rem7d) && s.Rem7d >= 0.0 ? ClampPercent(s.Rem7d) : -1.0
                        });
                    }

                    if (cleaned.Count == 0)
                    {
                        continue;
                    }

                    cleaned.Sort(CompareSamplesByTicks);
                    if (cleaned.Count > MaxSamplesPerApp)
                    {
                        cleaned.RemoveRange(0, cleaned.Count - MaxSamplesPerApp);
                    }

                    _history[kv.Key.Trim()] = cleaned;
                }
            }
        }

        private static Dictionary<string, List<QuotaHistorySample>> TryLoadFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return null;
                }

                string json = ConfigManager.ReadAllTextShared(path);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return null;
                }

                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxJsonLength };
                return serializer.Deserialize<Dictionary<string, List<QuotaHistorySample>>>(json);
            }
            catch
            {
                return null;
            }
        }

        private void SaveToDiskLocked()
        {
            try
            {
                var plainDict = new Dictionary<string, List<QuotaHistorySample>>(_history.Count);
                foreach (KeyValuePair<string, List<QuotaHistorySample>> kv in _history)
                {
                    if (kv.Value != null && kv.Value.Count > 0)
                    {
                        plainDict[kv.Key] = kv.Value;
                    }
                }

                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxJsonLength };
                string json = serializer.Serialize(plainDict);
                ConfigManager.WriteFileAtomic(_historyFilePath, json);
            }
            catch
            {
                // Ignore persistence errors gracefully
            }
        }

        private static bool PruneSamplesInPlace(List<QuotaHistorySample> samples, long cutoffTicks, long nowTicks)
        {
            int before = samples.Count;
            long maxTicks = nowTicks <= DateTime.MaxValue.Ticks - TimeSpan.FromMinutes(5.0).Ticks
                ? nowTicks + TimeSpan.FromMinutes(5.0).Ticks
                : DateTime.MaxValue.Ticks;

            samples.RemoveAll(delegate(QuotaHistorySample s)
            {
                return s == null || s.UtcTicks < cutoffTicks || s.UtcTicks > maxTicks || !IsFinite(s.Rem5h);
            });
            return samples.Count != before;
        }

        private static int CompareSamplesByTicks(QuotaHistorySample a, QuotaHistorySample b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            return a.UtcTicks.CompareTo(b.UtcTicks);
        }

        private static string FormatDurationMinutes(int totalMinutes)
        {
            if (totalMinutes >= 60)
            {
                int hours = totalMinutes / 60;
                int mins = totalMinutes % 60;
                if (mins > 0)
                {
                    return string.Format(CultureInfo.InvariantCulture, "{0}h {1}m", hours, mins);
                }
                return string.Format(CultureInfo.InvariantCulture, "{0}h", hours);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0}m", totalMinutes);
        }

        private static long SafeSubtractTicks(long value, long delta)
        {
            if (delta <= 0) return value;
            return value > delta ? value - delta : 0;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static double ClampPercent(double value)
        {
            if (double.IsNaN(value) || value < 0.0) return 0.0;
            if (double.IsInfinity(value) || value > 100.0) return 100.0;
            return value;
        }

        private static double ClampUnit(double value)
        {
            if (double.IsNaN(value) || value < 0.0) return 0.0;
            if (double.IsInfinity(value) || value > 1.0) return 1.0;
            return value;
        }

        public static string RunSelfTest()
        {
            DateTime now = DateTime.UtcNow;

            // Test 1: Steady burn (100% -> 70% over 60 min) with reset 4h away
            var steadySamples = new List<QuotaHistorySample>
            {
                new QuotaHistorySample { UtcTicks = now.AddMinutes(-60).Ticks, Rem5h = 100.0, Rem7d = 80.0 },
                new QuotaHistorySample { UtcTicks = now.AddMinutes(-30).Ticks, Rem5h = 85.0, Rem7d = 79.0 },
                new QuotaHistorySample { UtcTicks = now.Ticks, Rem5h = 70.0, Rem7d = 78.0 }
            };
            var steadyQuota = new ProviderQuota
            {
                ProviderId = "claude",
                Status = QuotaStatus.Live,
                Primary = new QuotaWindow
                {
                    Label = "5h",
                    UsedPercent = 30.0,
                    RemainingPercent = 70.0,
                    ResetsAtUtc = now.AddHours(4)
                }
            };
            BurnRateMetrics m1 = ComputeMetricsFromSamples("claude", steadySamples, steadyQuota);
            if (Math.Abs(m1.BurnPercentPerHour - 30.0) > 1.0)
            {
                return "FAIL Test 1: expected ~30%/h, got " + m1.BurnPercentPerHour.ToString("0.00", CultureInfo.InvariantCulture);
            }
            if (!m1.EstimatedMinutesToEmpty.HasValue || Math.Abs(m1.EstimatedMinutesToEmpty.Value - 140) > 3)
            {
                return "FAIL Test 1: expected ETA ~140m, got " + (m1.EstimatedMinutesToEmpty.HasValue ? m1.EstimatedMinutesToEmpty.Value.ToString(CultureInfo.InvariantCulture) : "null");
            }
            if (!m1.WillHitLimitBeforeReset)
            {
                return "FAIL Test 1: expected WillHitLimitBeforeReset = true";
            }
            if (m1.SummaryText.IndexOf(L.T("before reset", "vor Reset"), StringComparison.Ordinal) < 0)
            {
                return "FAIL Test 1: unexpected SummaryText: " + m1.SummaryText;
            }
            if (m1.SparklinePoints.Count < 12 || m1.SparklinePoints.Count > 24)
            {
                return "FAIL Test 1: expected 12..24 sparkline points, got " + m1.SparklinePoints.Count.ToString(CultureInfo.InvariantCulture);
            }
            for (int i = 0; i < m1.SparklinePoints.Count; i++)
            {
                float p = m1.SparklinePoints[i];
                if (float.IsNaN(p) || p < 0.0f || p > 1.0f)
                {
                    return "FAIL Test 1: sparkline point out of range: " + p.ToString(CultureInfo.InvariantCulture);
                }
            }

            // Test 2: Reset jump handling (20% -> 100% -> 85% over 30 min)
            var resetSamples = new List<QuotaHistorySample>
            {
                new QuotaHistorySample { UtcTicks = now.AddMinutes(-60).Ticks, Rem5h = 20.0, Rem7d = 60.0 },
                new QuotaHistorySample { UtcTicks = now.AddMinutes(-30).Ticks, Rem5h = 100.0, Rem7d = 60.0 },
                new QuotaHistorySample { UtcTicks = now.Ticks, Rem5h = 85.0, Rem7d = 59.0 }
            };
            var resetQuota = new ProviderQuota
            {
                ProviderId = "claude",
                Status = QuotaStatus.Live,
                Primary = new QuotaWindow
                {
                    Label = "5h",
                    UsedPercent = 15.0,
                    RemainingPercent = 85.0,
                    ResetsAtUtc = now.AddHours(4.5)
                }
            };
            BurnRateMetrics m2 = ComputeMetricsFromSamples("claude", resetSamples, resetQuota);
            if (Math.Abs(m2.BurnPercentPerHour - 30.0) > 1.0)
            {
                return "FAIL Test 2: expected ~30%/h after reset, got " + m2.BurnPercentPerHour.ToString("0.00", CultureInfo.InvariantCulture);
            }
            if (!m2.EstimatedMinutesToEmpty.HasValue || Math.Abs(m2.EstimatedMinutesToEmpty.Value - 170) > 3)
            {
                return "FAIL Test 2: expected ETA ~170m, got " + (m2.EstimatedMinutesToEmpty.HasValue ? m2.EstimatedMinutesToEmpty.Value.ToString(CultureInfo.InvariantCulture) : "null");
            }

            // Test 3: Healthy burn that outlasts reset (100% -> 90% over 60 min, reset in 2h)
            var healthySamples = new List<QuotaHistorySample>
            {
                new QuotaHistorySample { UtcTicks = now.AddMinutes(-60).Ticks, Rem5h = 100.0, Rem7d = 90.0 },
                new QuotaHistorySample { UtcTicks = now.Ticks, Rem5h = 90.0, Rem7d = 89.0 }
            };
            var healthyQuota = new ProviderQuota
            {
                ProviderId = "codex",
                Status = QuotaStatus.Local,
                Primary = new QuotaWindow
                {
                    Label = "5h",
                    UsedPercent = 10.0,
                    RemainingPercent = 90.0,
                    ResetsAtUtc = now.AddHours(2)
                }
            };
            BurnRateMetrics m3 = ComputeMetricsFromSamples("codex", healthySamples, healthyQuota);
            if (Math.Abs(m3.BurnPercentPerHour - 10.0) > 1.0)
            {
                return "FAIL Test 3: expected ~10%/h, got " + m3.BurnPercentPerHour.ToString("0.00", CultureInfo.InvariantCulture);
            }
            if (m3.WillHitLimitBeforeReset)
            {
                return "FAIL Test 3: expected WillHitLimitBeforeReset = false";
            }
            if (m3.SummaryText.IndexOf(L.T("lasts until reset", "reicht bis Reset"), StringComparison.Ordinal) < 0)
            {
                return "FAIL Test 3: unexpected SummaryText: " + m3.SummaryText;
            }

            // Test 4: SmartRecommender triggers on low vs high and stays silent when all > 60%
            var tracker = new BurnRateTracker(null);
            var apps = new List<TrackedAppProfile>
            {
                new TrackedAppProfile { Id = "claude", DisplayName = "Claude" },
                new TrackedAppProfile { Id = "codex", DisplayName = "Codex" }
            };
            var unbalancedQuotas = new Dictionary<string, ProviderQuota>
            {
                {
                    "claude",
                    new ProviderQuota
                    {
                        ProviderId = "claude",
                        Status = QuotaStatus.Live,
                        Primary = new QuotaWindow { Label = "5h", UsedPercent = 82.0, RemainingPercent = 18.0 }
                    }
                },
                {
                    "codex",
                    new ProviderQuota
                    {
                        ProviderId = "codex",
                        Status = QuotaStatus.Local,
                        Primary = new QuotaWindow { Label = "5h", UsedPercent = 5.0, RemainingPercent = 95.0 }
                    }
                }
            };
            SmartRecommendation recWarn = tracker.ComputeRecommendation(apps, unbalancedQuotas);
            string expectedRec = L.F("Tip: {0} still has {1}% free", "Tipp: {0} hat noch {1}% frei", "Codex", "95");
            if (!recWarn.ShouldWarnSwitch || recWarn.BestAppId != "codex" || recWarn.BestAppName != "Codex" ||
                Math.Abs(recWarn.BestRemainingPercent - 95.0) > 0.1 ||
                recWarn.BannerText != expectedRec)
            {
                return "FAIL Test 4a: unexpected recommendation: warn=" + recWarn.ShouldWarnSwitch +
                    " best=" + recWarn.BestAppId + " text=" + recWarn.BannerText;
            }

            var healthyQuotas = new Dictionary<string, ProviderQuota>
            {
                {
                    "claude",
                    new ProviderQuota
                    {
                        ProviderId = "claude",
                        Status = QuotaStatus.Live,
                        Primary = new QuotaWindow { Label = "5h", UsedPercent = 35.0, RemainingPercent = 65.0 }
                    }
                },
                {
                    "codex",
                    new ProviderQuota
                    {
                        ProviderId = "codex",
                        Status = QuotaStatus.Local,
                        Primary = new QuotaWindow { Label = "5h", UsedPercent = 5.0, RemainingPercent = 95.0 }
                    }
                }
            };
            SmartRecommendation recOk = tracker.ComputeRecommendation(apps, healthyQuotas);
            if (recOk.ShouldWarnSwitch || !string.IsNullOrEmpty(recOk.BannerText))
            {
                return "FAIL Test 4b: expected silent recommendation when all > 60%, got warn=" +
                    recOk.ShouldWarnSwitch + " text=" + recOk.BannerText;
            }

            // Test 5: Insufficient history -> empty sparkline & empty summary
            var singleSample = new List<QuotaHistorySample>
            {
                new QuotaHistorySample { UtcTicks = now.Ticks, Rem5h = 80.0, Rem7d = 70.0 }
            };
            BurnRateMetrics m5 = ComputeMetricsFromSamples("claude", singleSample, steadyQuota);
            if (m5.SparklinePoints.Count != 0 || !string.IsNullOrEmpty(m5.SummaryText) || m5.BurnPercentPerHour != 0.0)
            {
                return "FAIL Test 5: expected empty metrics for < 2 samples";
            }

            // Test 6: Stable usage -> "Verbrauch stabil"
            var flatSamples = new List<QuotaHistorySample>
            {
                new QuotaHistorySample { UtcTicks = now.AddMinutes(-30).Ticks, Rem5h = 80.0, Rem7d = 70.0 },
                new QuotaHistorySample { UtcTicks = now.Ticks, Rem5h = 80.0, Rem7d = 70.0 }
            };
            var flatQuota = new ProviderQuota
            {
                ProviderId = "claude",
                Status = QuotaStatus.Live,
                Primary = new QuotaWindow { Label = "5h", UsedPercent = 20.0, RemainingPercent = 80.0 }
            };
            BurnRateMetrics m6 = ComputeMetricsFromSamples("claude", flatSamples, flatQuota);
            if (m6.BurnPercentPerHour != 0.0 || m6.EstimatedMinutesToEmpty.HasValue || m6.SummaryText != L.T("Usage steady", "Verbrauch stabil"))
            {
                return "FAIL Test 6: expected stable summary, got burn=" + m6.BurnPercentPerHour + " text=" + m6.SummaryText;
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "PASS: Test1({0:0.0}%/h, {1}m, warn={2}, '{3}', pts={4}) | Test2({5:0.0}%/h, {6}m) | Test3({7:0.0}%/h, warn={8}, '{9}') | Test4(warn='{10}', silent={11}) | Test5(empty=ok) | Test6('{12}')",
                m1.BurnPercentPerHour,
                m1.EstimatedMinutesToEmpty.Value,
                m1.WillHitLimitBeforeReset,
                m1.SummaryText,
                m1.SparklinePoints.Count,
                m2.BurnPercentPerHour,
                m2.EstimatedMinutesToEmpty.Value,
                m3.BurnPercentPerHour,
                m3.WillHitLimitBeforeReset,
                m3.SummaryText,
                recWarn.BannerText,
                !recOk.ShouldWarnSwitch,
                m6.SummaryText);
        }
    }
}
