using System.Net.Http.Json;
using System.Text.Json;
using SensorMonitor.Ingest;
using SensorMonitor.Ingest.Validation;

Console.OutputEncoding = System.Text.Encoding.UTF8;

Console.WriteLine("====================================================================");
Console.WriteLine("  ForgeGuard Industrial IoT - C# MQTT Telemetry Subscriber (N3/N4)  ");
Console.WriteLine("====================================================================");

string host = Environment.GetEnvironmentVariable("MQTT_BROKER_HOST") ?? "127.0.0.1";
int port = int.TryParse(Environment.GetEnvironmentVariable("MQTT_BROKER_PORT"), out var envPort) ? envPort : 1883;
string username = Environment.GetEnvironmentVariable("MQTT_USERNAME") ?? "forgeguard_sub";
string? password = Environment.GetEnvironmentVariable("MQTT_PASSWORD");
string topic = "factory/line1/+/telemetry";
string webUrl = (Environment.GetEnvironmentVariable("FORGEGUARD_WEB_URL") ?? "http://127.0.0.1:5050").TrimEnd('/');
string internalKey = Environment.GetEnvironmentVariable("INTERNAL_INGEST_KEY") ?? "forgeguard-local-ingest-key";
bool validateDevices = true;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i].ToLowerInvariant())
    {
        case "--host" or "-h" when i + 1 < args.Length:
            host = args[++i];
            break;
        case "--port" or "-p" when i + 1 < args.Length:
            if (int.TryParse(args[++i], out var p)) port = p;
            break;
        case "--user" or "-u" when i + 1 < args.Length:
            username = args[++i];
            break;
        case "--pass" when i + 1 < args.Length:
            password = args[++i];
            break;
        case "--topic" or "-t" when i + 1 < args.Length:
            topic = args[++i];
            break;
        case "--web-url" when i + 1 < args.Length:
            webUrl = args[++i].TrimEnd('/');
            break;
        case "--internal-key" when i + 1 < args.Length:
            internalKey = args[++i];
            break;
        case "--no-validate":
            validateDevices = false;
            break;
        case "--help":
            PrintUsage();
            return;
    }
}

if (string.IsNullOrEmpty(password) && !Console.IsInputRedirected)
{
    Console.Write($"Enter MQTT password for user '{username}' (press Enter to skip): ");
    password = ReadMaskedPassword();
    Console.WriteLine();
}

Console.WriteLine($"[Config] Broker Host       : {host}:{port}");
Console.WriteLine($"[Config] Username          : {username}");
Console.WriteLine($"[Config] Topic Filter      : {topic} (+ /status LWT)");
Console.WriteLine($"[Config] Web Backend       : {webUrl}");
Console.WriteLine($"[Config] QoS Level         : 1 (AtLeastOnce)");
Console.WriteLine($"[Config] Device Validation : {(validateDevices ? "Enabled" : "Disabled")}");
Console.WriteLine("--------------------------------------------------------------------");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    Console.WriteLine("\n[Shutdown] Stopping subscriber gracefully...");
    cts.Cancel();
};

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
http.DefaultRequestHeaders.Add("X-ForgeGuard-Internal-Key", internalKey);

var validator = new MessageValidator(new ValidationOptions
{
    KnownDevices = validateDevices
        ? new HashSet<string>(MqttSubscriber.SupportedDeviceIds, StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase)
});
var livenessDiag = new SensorLivenessMonitor();

await using var subscriber = new MqttSubscriber(
    brokerHost: host,
    brokerPort: port,
    username: username,
    password: string.IsNullOrEmpty(password) ? null : password,
    topicFilter: topic,
    validateSupportedDevices: validateDevices);

subscriber.Connected += () =>
{
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine($"[INFO] Connected to broker at {host}:{port} (QoS 1)");
    Console.ResetColor();
};

subscriber.Disconnected += reason =>
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"[WARN] Disconnected from broker: {reason}");
    Console.ResetColor();
};

subscriber.ReadingReceived += async reading =>
{
    string readingTopic = $"factory/line1/{reading.DeviceId}/telemetry";
    string payload = JsonSerializer.Serialize(new
    {
        device_id = reading.DeviceId,
        time = reading.Time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
        vibration = reading.Vibration,
        temp = reading.Temp
    });

    if (validateDevices)
    {
        var check = validator.Validate(readingTopic, payload, DateTime.UtcNow);
        if (!check.IsValid)
        {
            Console.WriteLine($"[DROP] {reading.DeviceId} rejected: {string.Join(", ", check.Errors)}");
            return;
        }
    }

    livenessDiag.RecordHeartbeat(reading.DeviceId, reading.Time);

    try
    {
        var res = await http.PostAsJsonAsync($"{webUrl}/api/internal/telemetry", new
        {
            device_id = reading.DeviceId,
            time = reading.Time,
            vibration = reading.Vibration,
            temp = reading.Temp
        }, cts.Token);
        if (!res.IsSuccessStatusCode)
            Console.WriteLine($"[WARN] Web /api/internal/telemetry returned {(int)res.StatusCode}");
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        Console.WriteLine($"[WARN] Failed to forward telemetry to Web: {ex.Message}");
    }
};

subscriber.StatusReceived += async status =>
{
    Console.WriteLine($"[LWT/STATUS] {status.DeviceId} -> {status.Status} (source={status.Source})");
    try
    {
        var res = await http.PostAsJsonAsync($"{webUrl}/api/internal/status", new
        {
            device_id = status.DeviceId,
            status = status.Status,
            source = status.Source,
            timestamp = status.TimestampUtc
        }, cts.Token);
        if (!res.IsSuccessStatusCode)
            Console.WriteLine($"[WARN] Web /api/internal/status returned {(int)res.StatusCode}");
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        Console.WriteLine($"[WARN] Failed to forward status to Web: {ex.Message}");
    }
};

subscriber.ParseError += (rawPayload, ex) =>
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"[ERROR] Failed to parse payload: {ex.Message}");
    Console.ResetColor();
};

try
{
    await subscriber.ConnectAsync(cts.Token);
    await Task.Delay(Timeout.Infinite, cts.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("[INFO] Subscriber stopped.");
}
finally
{
    await subscriber.DisconnectAsync();
}

static void PrintUsage()
{
    Console.WriteLine("Usage: dotnet run --project csharp/SensorMonitor.Ingest [options]");
    Console.WriteLine("  --host, -h <ip>       Broker IP/hostname (default: 127.0.0.1)");
    Console.WriteLine("  --port, -p <port>     Broker port (default: 1883)");
    Console.WriteLine("  --user, -u <user>     Username (default: forgeguard_sub)");
    Console.WriteLine("  --pass <password>     Password (or MQTT_PASSWORD)");
    Console.WriteLine("  --web-url <url>       Web backend base URL (default: http://127.0.0.1:5050)");
    Console.WriteLine("  --internal-key <key>  Internal ingest header key");
    Console.WriteLine("  --no-validate         Allow arbitrary device IDs");
}

static string ReadMaskedPassword()
{
    var sb = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace && sb.Length > 0)
        {
            sb.Length--;
            Console.Write("\b \b");
        }
        else if (!char.IsControl(key.KeyChar))
        {
            sb.Append(key.KeyChar);
            Console.Write("*");
        }
    }
    return sb.ToString();
}
