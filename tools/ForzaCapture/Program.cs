// Standalone Forza telemetry capture.
//
// Listens on the Forza "Data Out" UDP port, runs each packet through the SAME
// ForzaUdpTelemetrySource the plugin uses (so this validates the real parser,
// including the new front slip-angle / suspension-load fields), and writes one
// CSV row per frame via FfbCaptureLog. The game-FFB column is empty here: the
// FFB tap lives in the SimHub plugin, not in this standalone tool. The point of
// this tool is (a) prove the new fields are populated by real Forza data and
// (b) start collecting the telemetry half of the remodel dataset right now.
//
// Run:
//   dotnet run --project tools/ForzaCapture -- [port] [outCsvPath]
// Defaults: port 5300, ./forza_capture.csv
//
// In Forza: Settings -> HUD & Gameplay -> UDP RACE TELEMETRY = ON,
//   IP ADDRESS 127.0.0.1, DATA OUT PORT = the port below.

using System;
using System.Globalization;
using System.Net;
using System.Threading;
using TrueforceForAll.Core;

internal static class Program
{
    private static int Main(string[] args)
    {
        int port = 5300;
        string outPath = "forza_capture.csv";
        if (args.Length >= 1 && int.TryParse(args[0], out int p)) port = p;
        if (args.Length >= 2) outPath = args[1];

        Console.WriteLine($"Forza capture -> listening UDP 0.0.0.0:{port}, writing \"{outPath}\"");
        Console.WriteLine($"In Forza: Data Out = ON, IP 127.0.0.1, Port {port}. Then drive.");
        Console.WriteLine("Ctrl+C to stop.\n");

        using var log = new FfbCaptureLog(outPath, Console.WriteLine);
        var src = new ForzaUdpTelemetrySource(port, IPAddress.Any) { Logger = Console.WriteLine };

        long frames = 0;
        src.OnFrame = f =>
        {
            log.LogRow(in f, gameFfb: null);   // no FFB tap in standalone mode
            // Live one-liner every ~30 frames so you can SEE the new fields move.
            if (++frames % 30 == 0)
            {
                Console.Write("\r" + string.Format(CultureInfo.InvariantCulture,
                    "frames={0,-7} hz={1,3:F0}  slipAngle={2,8:F4} rad  suspM={3,6:F3}  lat={4,6:F1} m/s2  spd={5,4:F0} km/h  slip={6,5:F2}   ",
                    frames, src.MeasuredHz,
                    f.FrontSlipAngleRad.GetValueOrDefault(),
                    f.FrontSuspTravelMeters.GetValueOrDefault(),
                    f.AccelerationSway.GetValueOrDefault(),
                    f.SpeedKmh,
                    f.WheelSlip.GetValueOrDefault()));
            }
        };
        src.Start();

        using var stop = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
        stop.Wait();

        src.Stop();
        Console.WriteLine($"\nStopped. {log.RowsWritten} rows -> \"{outPath}\"");
        if (src.PacketsReceived == 0)
            Console.WriteLine("WARNING: 0 packets received. Check Forza Data Out IP/port and Windows Firewall.");
        return 0;
    }
}
