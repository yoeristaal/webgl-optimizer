using System;
using System.IO;
using System.Text.Json;
using CrazyGames.Reporting;

internal static class CaptureRecoveryChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Main()
    {
        string output = Path.Combine(Path.GetTempPath(), "optimizer-recovery-build");
        const string started = "2026-11-28T15:00:00.0000000Z";
        var ticket = new CaptureRecoveryTicket { buildId = "build-a", startedUtc = started, outputPath = output, postprocessed = true };
        string saved = Path.Combine(Path.GetTempPath(), "optimizer-recovery-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var options = new JsonSerializerOptions { IncludeFields = true };
            File.WriteAllText(saved, JsonSerializer.Serialize(ticket, options));
            ticket = null; // Lose all in-memory pending state, as during domain reload.
            var recovered = JsonSerializer.Deserialize<CaptureRecoveryTicket>(File.ReadAllText(saved), options);
            Check(recovered.Decide(false, true, "build-a", started, output, "Succeeded") == CaptureRecoveryAction.Capture, "Successful pending capture did not recover.");
            Check(recovered.Decide(true, true, "build-a", started, output, "Succeeded") == CaptureRecoveryAction.Wait, "Capture must wait while busy.");
            Check(recovered.Decide(false, true, "build-a", started, output, "Unknown") == CaptureRecoveryAction.Wait, "Unknown result must wait.");
            foreach (string result in new[] { "Failed", "Cancelled" })
                Check(recovered.Decide(false, true, "build-a", started, output, result) == CaptureRecoveryAction.Failed, "Failed/cancelled report must not capture.");
            Check(recovered.Decide(false, false, "", "", "", "") == CaptureRecoveryAction.MissingReport, "Missing report accepted.");
            Check(!recovered.Matches("build-b", started, output), "Different finalized GUID accepted.");
            Check(!recovered.Matches("build-a", "2026-11-28T16:00:00Z", output), "Different build start accepted.");
            Check(!recovered.Matches("build-a", started, output + "-other"), "Different build output accepted.");
            Check(recovered.Matches("build-a", "2026-11-28T16:00:00+01:00", output), "Equivalent UTC identity rejected.");
            recovered.postprocessed = false;
            Check(recovered.Matches("finalized-guid", started, output), "Preprocess GUID finalization not supported.");
            recovered.schemaVersion = 99;
            Check(!recovered.Matches("build-a", started, output), "Unknown ticket schema accepted.");
            Console.WriteLine("Capture recovery checks passed: persisted identity, busy/unknown, failed/cancelled, missing/different report, GUID finalization.");
        }
        finally { File.Delete(saved); }
    }
}
