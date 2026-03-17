using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Verse;

namespace Analyzer.Profiling
{
    /// <summary>
    /// Exports full tick profile data as JSON files for external analysis.
    /// Designed for consumption by Claude Code or other automated tools.
    /// </summary>
    public static class ProfileExporter
    {
        private static string ExportDirectory => Path.Combine(GenFilePaths.SaveDataFolderPath, "Analyzer", "Exports");

        /// <summary>
        /// Export a full snapshot of all active profilers to a single JSON file.
        /// Returns the path to the written file.
        /// </summary>
        public static string ExportFullSnapshot(string label = null)
        {
            var dir = new DirectoryInfo(ExportDirectory);
            if (!dir.Exists) dir.Create();

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var fileName = string.IsNullOrEmpty(label)
                ? $"snapshot_{timestamp}.json"
                : $"snapshot_{label}_{timestamp}.json";

            var filePath = Path.Combine(ExportDirectory, fileName);
            var json = BuildFullSnapshotJson();

            File.WriteAllText(filePath, json, Encoding.UTF8);
            ThreadSafeLogger.Message($"[Analyzer] Exported profile snapshot to {filePath}");

            return filePath;
        }

        /// <summary>
        /// Builds the full snapshot JSON string from all active profilers.
        /// </summary>
        public static string BuildFullSnapshotJson()
        {
            var sb = new StringBuilder(64 * 1024);
            sb.Append("{\n");

            // Metadata
            sb.Append("  \"timestamp\": \"").Append(DateTime.Now.ToString("o")).Append("\",\n");
            sb.Append("  \"isProfiling\": ").Append(Analyzer.CurrentlyProfiling ? "true" : "false").Append(",\n");
            sb.Append("  \"isPaused\": ").Append(Analyzer.CurrentlyPaused ? "true" : "false").Append(",\n");
            sb.Append("  \"logCount\": ").Append(Analyzer.GetCurrentLogCount).Append(",\n");
            sb.Append("  \"category\": \"").Append(GUIController.CurrentCategory.ToString()).Append("\",\n");
            sb.Append("  \"updateAverage\": ").Append(ProfileController.updateAverage.ToString("F4")).Append(",\n");

            // Current sorted profile logs
            sb.Append("  \"profiles\": [\n");
            List<ProfileLog> logsCopy;
            lock (Analyzer.LogicLock)
            {
                logsCopy = new List<ProfileLog>(Analyzer.Logs);
            }

            for (int i = 0; i < logsCopy.Count; i++)
            {
                var log = logsCopy[i];
                sb.Append("    {\n");
                sb.Append("      \"key\": ").Append(JsonEscape(log.key)).Append(",\n");
                sb.Append("      \"label\": ").Append(JsonEscape(log.label)).Append(",\n");
                sb.Append("      \"mod\": ").Append(JsonEscape(GetModForType(log.type))).Append(",\n");
                sb.Append("      \"assembly\": ").Append(JsonEscape(log.type?.Assembly?.GetName()?.Name)).Append(",\n");
                sb.Append("      \"typeName\": ").Append(JsonEscape(log.type?.FullName)).Append(",\n");
                sb.Append("      \"methodName\": ").Append(JsonEscape(log.meth?.Name)).Append(",\n");
                sb.Append("      \"entries\": ").Append(log.entries).Append(",\n");
                sb.Append("      \"averageMs\": ").Append(log.average.ToString("F6")).Append(",\n");
                sb.Append("      \"maxMs\": ").Append(log.max.ToString("F6")).Append(",\n");
                sb.Append("      \"totalMs\": ").Append(log.total.ToString("F6")).Append(",\n");
                sb.Append("      \"calls\": ").Append(log.calls.ToString("F1")).Append(",\n");
                sb.Append("      \"percent\": ").Append(log.percent.ToString("F6")).Append(",\n");
                sb.Append("      \"pinned\": ").Append(log.pinned ? "true" : "false").Append("\n");
                sb.Append("    }");
                if (i < logsCopy.Count - 1) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("  ],\n");

            // Detailed time-series data for each profiler
            sb.Append("  \"timeSeries\": {\n");
            var profiles = new Dictionary<string, Profiler>(ProfileController.Profiles);
            int pIdx = 0;
            int pCount = profiles.Count;
            foreach (var kvp in profiles)
            {
                var prof = kvp.Value;
                if (prof.Empty) { pCount--; continue; }

                sb.Append("    ").Append(JsonEscape(kvp.Key)).Append(": {\n");
                sb.Append("      \"label\": ").Append(JsonEscape(prof.label)).Append(",\n");
                sb.Append("      \"currentIndex\": ").Append(prof.currentIndex).Append(",\n");

                // Export times array
                sb.Append("      \"times\": [");
                for (int i = 0; i < Profiler.RECORDS_HELD; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append(prof.times[i].ToString("F6"));
                }
                sb.Append("],\n");

                // Export hits array
                sb.Append("      \"hits\": [");
                for (int i = 0; i < Profiler.RECORDS_HELD; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append(prof.hits[i]);
                }
                sb.Append("]\n");

                sb.Append("    }");
                pIdx++;
                if (pIdx < pCount) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("  },\n");

            // Mod summary: aggregate time per mod
            sb.Append("  \"modSummary\": [\n");
            var modTimes = new Dictionary<string, (double totalMs, double avgMs, float calls, int methodCount)>();
            foreach (var log in logsCopy)
            {
                var mod = GetModForType(log.type);
                if (!modTimes.TryGetValue(mod, out var existing))
                    existing = (0, 0, 0, 0);

                modTimes[mod] = (
                    existing.totalMs + log.total,
                    existing.avgMs + log.average,
                    existing.calls + log.calls,
                    existing.methodCount + 1
                );
            }

            var sortedMods = modTimes.OrderByDescending(m => m.Value.totalMs).ToList();
            for (int i = 0; i < sortedMods.Count; i++)
            {
                var mod = sortedMods[i];
                sb.Append("    {\n");
                sb.Append("      \"mod\": ").Append(JsonEscape(mod.Key)).Append(",\n");
                sb.Append("      \"totalMs\": ").Append(mod.Value.totalMs.ToString("F6")).Append(",\n");
                sb.Append("      \"averageMs\": ").Append(mod.Value.avgMs.ToString("F6")).Append(",\n");
                sb.Append("      \"totalCalls\": ").Append(mod.Value.calls.ToString("F1")).Append(",\n");
                sb.Append("      \"methodCount\": ").Append(mod.Value.methodCount).Append("\n");
                sb.Append("    }");
                if (i < sortedMods.Count - 1) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("  ]\n");

            sb.Append("}");
            return sb.ToString();
        }

        /// <summary>
        /// Build a compact summary JSON (no time-series data) for quick polling.
        /// </summary>
        public static string BuildSummaryJson()
        {
            var sb = new StringBuilder(8 * 1024);
            sb.Append("{\n");
            sb.Append("  \"timestamp\": \"").Append(DateTime.Now.ToString("o")).Append("\",\n");
            sb.Append("  \"isProfiling\": ").Append(Analyzer.CurrentlyProfiling ? "true" : "false").Append(",\n");
            sb.Append("  \"isPaused\": ").Append(Analyzer.CurrentlyPaused ? "true" : "false").Append(",\n");
            sb.Append("  \"logCount\": ").Append(Analyzer.GetCurrentLogCount).Append(",\n");
            sb.Append("  \"category\": \"").Append(GUIController.CurrentCategory.ToString()).Append("\",\n");
            sb.Append("  \"updateAverage\": ").Append(ProfileController.updateAverage.ToString("F4")).Append(",\n");

            List<ProfileLog> logsCopy;
            lock (Analyzer.LogicLock)
            {
                logsCopy = new List<ProfileLog>(Analyzer.Logs);
            }

            sb.Append("  \"profiles\": [\n");
            for (int i = 0; i < logsCopy.Count; i++)
            {
                var log = logsCopy[i];
                sb.Append("    {\n");
                sb.Append("      \"key\": ").Append(JsonEscape(log.key)).Append(",\n");
                sb.Append("      \"label\": ").Append(JsonEscape(log.label)).Append(",\n");
                sb.Append("      \"mod\": ").Append(JsonEscape(GetModForType(log.type))).Append(",\n");
                sb.Append("      \"averageMs\": ").Append(log.average.ToString("F6")).Append(",\n");
                sb.Append("      \"maxMs\": ").Append(log.max.ToString("F6")).Append(",\n");
                sb.Append("      \"totalMs\": ").Append(log.total.ToString("F6")).Append(",\n");
                sb.Append("      \"calls\": ").Append(log.calls.ToString("F1")).Append(",\n");
                sb.Append("      \"percent\": ").Append(log.percent.ToString("F6")).Append("\n");
                sb.Append("    }");
                if (i < logsCopy.Count - 1) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("  ],\n");

            // Mod summary
            sb.Append("  \"modSummary\": [\n");
            var modTimes = new Dictionary<string, (double totalMs, double avgMs, float calls, int methodCount)>();
            foreach (var log in logsCopy)
            {
                var mod = GetModForType(log.type);
                if (!modTimes.TryGetValue(mod, out var existing))
                    existing = (0, 0, 0, 0);

                modTimes[mod] = (
                    existing.totalMs + log.total,
                    existing.avgMs + log.average,
                    existing.calls + log.calls,
                    existing.methodCount + 1
                );
            }

            var sortedMods = modTimes.OrderByDescending(m => m.Value.totalMs).ToList();
            for (int i = 0; i < sortedMods.Count; i++)
            {
                var mod = sortedMods[i];
                sb.Append("    {\n");
                sb.Append("      \"mod\": ").Append(JsonEscape(mod.Key)).Append(",\n");
                sb.Append("      \"totalMs\": ").Append(mod.Value.totalMs.ToString("F6")).Append(",\n");
                sb.Append("      \"averageMs\": ").Append(mod.Value.avgMs.ToString("F6")).Append(",\n");
                sb.Append("      \"totalCalls\": ").Append(mod.Value.calls.ToString("F1")).Append(",\n");
                sb.Append("      \"methodCount\": ").Append(mod.Value.methodCount).Append("\n");
                sb.Append("    }");
                if (i < sortedMods.Count - 1) sb.Append(",");
                sb.Append("\n");
            }
            sb.Append("  ]\n");

            sb.Append("}");
            return sb.ToString();
        }

        /// <summary>
        /// Build JSON for a single profiler's time-series data.
        /// </summary>
        public static string BuildProfilerDetailJson(string key)
        {
            if (!ProfileController.Profiles.TryGetValue(key, out var prof))
                return "{\"error\": \"Profiler not found\", \"key\": " + JsonEscape(key) + "}";

            var sb = new StringBuilder(32 * 1024);
            sb.Append("{\n");
            sb.Append("  \"key\": ").Append(JsonEscape(key)).Append(",\n");
            sb.Append("  \"label\": ").Append(JsonEscape(prof.label)).Append(",\n");
            sb.Append("  \"mod\": ").Append(JsonEscape(GetModForType(prof.type))).Append(",\n");
            sb.Append("  \"typeName\": ").Append(JsonEscape(prof.type?.FullName)).Append(",\n");
            sb.Append("  \"methodName\": ").Append(JsonEscape(prof.meth?.Name)).Append(",\n");
            sb.Append("  \"currentIndex\": ").Append(prof.currentIndex).Append(",\n");
            sb.Append("  \"empty\": ").Append(prof.Empty ? "true" : "false").Append(",\n");

            sb.Append("  \"times\": [");
            for (int i = 0; i < Profiler.RECORDS_HELD; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(prof.times[i].ToString("F6"));
            }
            sb.Append("],\n");

            sb.Append("  \"hits\": [");
            for (int i = 0; i < Profiler.RECORDS_HELD; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(prof.hits[i]);
            }
            sb.Append("]\n");

            sb.Append("}");
            return sb.ToString();
        }

        /// <summary>
        /// Resolve mod name from a Type's assembly using ModInfoCache.
        /// </summary>
        internal static string GetModForType(Type type)
        {
            if (type == null) return "Unknown";

            var asmFullName = type.Assembly.FullName;
            if (asmFullName.Contains("Assembly-CSharp")) return "RimWorld Core";
            if (asmFullName.Contains("UnityEngine")) return "Unity Engine";
            if (asmFullName.Contains("System")) return "System";

            if (ModInfoCache.AssemblyToModname.TryGetValue(asmFullName, out var modName))
                return modName;

            return "Unknown (" + type.Assembly.GetName().Name + ")";
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "null";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
        }
    }
}
