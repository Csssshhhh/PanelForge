using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PanelForge;
using System.Globalization;

internal static class LoadProbe
{
    // Keep accepted peers open until the collector has fully drained. Closing
    // them first injects a spurious disconnect at the end of the run.
    sealed class Peers : IDisposable
    {
        readonly System.Collections.Concurrent.ConcurrentBag<TcpClient> clients = [];
        public TcpClient Hold(TcpClient socket) { clients.Add(socket); return socket; }
        public void Dispose() { foreach (var socket in clients) socket.Dispose(); }
    }

    // Reproducible workload, no physical devices or Windows group membership required.
    public static int Run(int seconds, string folder)
    {
        if (seconds < 5 || seconds > 172800 || Directory.Exists(folder)) throw new ArgumentException("Specify 5–172800 seconds and a new output folder.");
        Directory.CreateDirectory(folder);
        var trace = Path.Combine(folder, "monitor.csv");
        File.WriteAllText(trace, "seconds,frames,screenUpdates,p95_ms,workingSetMB,missed,queueLost,rendered,errors\n");
        using var process = Process.GetCurrentProcess();
        using var done = new CancellationTokenSource();
        var servers = Enumerable.Range(0, 4).Select(i => new TcpListener(IPAddress.Loopback, 0)).ToList();
        var p = new Project { Simulation = false, Width = 1440, Height = 900 };
        for (int i = 0; i < 4; i++)
        {
            servers[i].Start();
            p.Devices.Add(new Device { Id = "M" + i, Driver = Driver.TcpFrame, Endpoint = "127.0.0.1", Port = ((IPEndPoint)servers[i].LocalEndpoint).Port, Header = "", Size = 200, Check = Checksum.None, Sample = new string('0', 400) });
            for (int k = 0; k < 50; k++) p.Tags.Add(new Tag { Device = "M" + i, Id = "P" + (i + 4 * k), Address = k * 4, Period = 200, Type = FieldType.UInt32, Scale = 1, Order = Order.ABCD, Record = k < 5 });
        }
        var sheet = p.Sheets[0];
        for (int i = 0; i < 59; i++) sheet.Items.Add(new Widget { Title = "P" + i, Kind = Kind.数值, Bind = "P" + i, Width = 142, Height = 101, X = i % 10 * 144, Y = i / 10 * 102, FontSize = 16, Digits = 0 });
        sheet.Items.Add(new Widget { Kind = Kind.趋势, Title = "Monitor", Bind = "P0,P1,P2,P3", Width = 1440, Height = 280, Y = 616, Seconds = 300 });
        using var peers = new Peers();
        using var session = new Session(p, true, folder);
        var canvas = new Canvas { Width = p.Width, Height = p.Height, Background = Brushes.White };
        var cards = new List<Card>();
        foreach (var widget in sheet.Items)
        {
            var card = new Card(p, widget, session); cards.Add(card); Canvas.SetLeft(card, widget.X); Canvas.SetTop(card, widget.Y); canvas.Children.Add(card);
        }
        canvas.Measure(new(p.Width, p.Height)); canvas.Arrange(new Rect(0, 0, p.Width, p.Height));
        var surface = new RenderTargetBitmap(p.Width, p.Height, 96, 96, PixelFormats.Pbgra32);
        var clock = Stopwatch.StartNew();
        long sent = 0, displayed = 0, skipped = 0;
        async Task Simulate(TcpListener server)
        {
            var peer = peers.Hold(await server.AcceptTcpClientAsync(done.Token));
            peer.NoDelay = true;
            var stream = peer.GetStream(); var buf = new byte[200];
            long next = clock.ElapsedMilliseconds;
            while (!done.IsCancellationRequested)
            {
                uint stamp = (uint)clock.ElapsedMilliseconds;
                for (int i = 0; i < 50; i++) BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(i * 4), stamp);
                await stream.WriteAsync(buf, done.Token); Interlocked.Increment(ref sent);
                next = Math.Max(next + 200, clock.ElapsedMilliseconds + 1); await Task.Delay((int)Math.Max(1, next - clock.ElapsedMilliseconds), done.Token);
            }
        }
        var producers = servers.Select(Simulate).ToArray();
        var dist = new long[10001]; var seen = new long[4];
        long checkpoint = 0, draws = 0, nextDraw = 0;
        session.Start();
        void Report()
        {
            long sum = 0; int pct = 0; for (; pct < dist.Length; pct++) { sum += dist[pct]; if (sum >= displayed * .95) break; }
            process.Refresh();
            var line = FormattableString.Invariant($"{clock.Elapsed.TotalSeconds:F2},{sent},{displayed},{pct},{process.WorkingSet64 / 1048576.0:F1},{skipped},{session.History.Missing},{draws},{session.Fault}{session.History.Error}");
            Console.WriteLine(line); File.AppendAllText(trace, line + "\n");
        }
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            if (producers.Any(t => t.IsFaulted)) throw new IOException("Loopback simulator failed");
            long[] stamps = Enumerable.Range(0, 4).Select(i => (long)(session.Get("P" + i) ?? 0)).ToArray();
            foreach (var c in cards) c.Update(draws % 6 == 0);
            canvas.UpdateLayout(); surface.Clear(); surface.Render(canvas); draws++;
            long now = clock.ElapsedMilliseconds;
            for (int i = 0; i < 4; i++)
            {
                if (stamps[i] <= seen[i]) continue;
                if (seen[i] > 0) skipped += Math.Max(0, (long)Math.Round((stamps[i] - seen[i]) / 200d) - 1);
                seen[i] = stamps[i]; dist[Math.Min(10000, now - stamps[i])]++; displayed++;
            }
            if (now >= checkpoint) { Report(); checkpoint = now + 10000; }
            nextDraw = Math.Max(now, nextDraw + 100); Thread.Sleep((int)Math.Max(1, nextDraw - now));
        }
        Report(); done.Cancel();
        try { Task.WaitAll(producers); } catch (AggregateException e) when (e.InnerExceptions.All(x => x is OperationCanceledException)) { }
        foreach (var server in servers) server.Stop();
        // The wall-clock duration includes sleep. Flag a suspended machine instead of counting it as continuous operation.
        double AverageWindow(double start, double end) => File.ReadLines(trace).Skip(1)
            .Select(s => s.Split(',')).Select(parts => (time: double.Parse(parts[0], CultureInfo.InvariantCulture), mb: double.Parse(parts[4], CultureInfo.InvariantCulture)))
            .Where(v => v.time >= start && v.time < end).Select(v => v.mb).DefaultIfEmpty(0).Average();
        var first = AverageWindow(300, 2100);
        var last = AverageWindow(seconds - 1800, seconds);
        bool workingSetOk = seconds < 3900 || first > 0 && last <= first * 1.15;
        if (seconds >= 3900) Console.WriteLine($"Working set mean after warm-up {first:F2} MB; final {last:F2} MB");
        return workingSetOk && displayed >= seconds * 19 && dist.Take(251).Sum() >= displayed * .95 && session.History.Missing == 0 && session.Fault == "" && session.History.Error == "" ? 0 : 1;
    }
}
