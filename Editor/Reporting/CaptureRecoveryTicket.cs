using System;
using System.IO;

namespace CrazyGames.Reporting
{
    internal enum CaptureRecoveryAction { Wait, Capture, Failed, MissingReport, DifferentBuild }

    // Contains only durable identity, never a Unity object reference. Kept independent of Unity APIs for regression checks.
    [Serializable]
    internal sealed class CaptureRecoveryTicket
    {
        public int schemaVersion = 1;
        public string buildId, startedUtc, outputPath;
        public bool postprocessed;

        internal bool Matches(string id, string started, string output)
        {
            if (schemaVersion != 1 || string.IsNullOrEmpty(startedUtc) || string.IsNullOrEmpty(outputPath)) return false;
            if (!DateTime.TryParse(startedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var expected) ||
                !DateTime.TryParse(started, null, System.Globalization.DateTimeStyles.RoundtripKind, out var actual) ||
                expected.ToUniversalTime() != actual.ToUniversalTime()) return false;
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(Path.GetFullPath(outputPath), Path.GetFullPath(output), comparison)) return false;
            // Some build pipelines finalize the GUID after preprocessing; start time and path protect pre-build tickets.
            return !postprocessed || string.IsNullOrEmpty(buildId) || buildId == new string('0', 32) || buildId == id;
        }

        internal CaptureRecoveryAction Decide(bool busy, bool reportExists, string id, string started, string output, string result)
        {
            if (busy) return CaptureRecoveryAction.Wait;
            if (!reportExists) return CaptureRecoveryAction.MissingReport;
            if (!Matches(id, started, output)) return CaptureRecoveryAction.DifferentBuild;
            if (result == "Unknown") return CaptureRecoveryAction.Wait;
            return result == "Succeeded" ? CaptureRecoveryAction.Capture : CaptureRecoveryAction.Failed;
        }
    }
}
