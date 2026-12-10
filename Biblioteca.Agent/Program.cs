// Biblioteca.Agent (actualizat pentru Î8 și proiect)
// 1 = inspector (fara model de limbaj): ce vede clientul MCP
// 2 = agentul: Ollama + tool-urile MCP ale Bibliotecii
// 3 = căutare în documente (search_documents), fără model: fragmentele și scorurile
// 4 = evaluare pe eval.json (recall@1/3/5); scrie automat results/<configuratie>.json
// 5 = Proiect Q5: REST + JSON vs gRPC (timp și octeți)
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenAI;
using System.ClientModel;
using Grpc.Core;
using Grpc.Net.Client;
using Biblioteca.Catalog;

// Portul https al aplicatiei Biblioteca (launchSettings.json)
const string McpEndpoint = "https://localhost:7029/mcp";
const string OllamaEndpoint = "http://localhost:11434/v1";
const string Model = "llama3.2";

var transport = new HttpClientTransport(new HttpClientTransportOptions
{
    Endpoint = new Uri(McpEndpoint)
});
await using McpClient mcp = await McpClient.CreateAsync(transport);
IList<McpClientTool> tools = await mcp.ListToolsAsync();

Console.Write("1 Inspector; 2 Agent; 3 Căutare în documente; 4 Evaluare; 5 REST vs gRPC > ");
switch (Console.ReadLine())
{
    case "1": await Inspector(); break;
    case "3": await CautareDocumente(); break;
    case "4": await Evaluare(); break;
    case "5": await Masurare(); break;          // Proiect Q5
    default: await Agent(); break;
}

// Proiect Q5 · La ce volum devine gRPC mai rapid decât REST + JSON?
// C1: REST + JSON · C2: gRPC unar · C3: gRPC streaming
async Task Masurare()
{
    const string Server = "https://localhost:7029";
    const int Repetari = 20;                    // apeluri măsurate; se afișează media

    using var http = new HttpClient { BaseAddress = new Uri(Server) };
    using var canal = GrpcChannel.ForAddress(Server,
        new GrpcChannelOptions { MaxReceiveMessageSize = 50 * 1024 * 1024 });   // 10.000 de cărți depășesc limita implicită de 4 MB
    var grpc = new CatalogService.CatalogServiceClient(canal);

    Console.Write("Câte cărți (1–10000, Enter = toate volumele 10 / 100 / 1000 / 10000): ");
    int[] volume = int.TryParse(Console.ReadLine(), out var n) ? [n] : [10, 100, 1000, 10000];

    foreach (var count in volume)
    {
        Console.WriteLine($"\n=== {count} cărți ===");

        // C1: REST + JSON — octeți = lungimea răspunsului JSON
        await Masoara("C1 REST + JSON", async () =>
        {
            var bytes = await http.GetByteArrayAsync($"/api/catalog?count={count}");
            JsonSerializer.Deserialize<List<CarteDto>>(bytes, JsonSerializerOptions.Web);
            return bytes.Length;
        });

        // C2: gRPC unar — toate cărțile într-un mesaj (+5 octeți antetul gRPC)
        await Masoara("C2 gRPC unar", async () =>
        {
            var reply = await grpc.GetBooksAsync(new BooksRequest { Count = count });
            return reply.CalculateSize() + 5;
        });

        // C3: gRPC streaming — câte un mesaj pentru fiecare carte
        await Masoara("C3 gRPC streaming", async () =>
        {
            using var call = grpc.StreamBooks(new BooksRequest { Count = count });
            long total = 0;
            await foreach (var carte in call.ResponseStream.ReadAllAsync())
                total += carte.CalculateSize() + 5;
            return total;
        });
    }

    // un apel de încălzire (nemăsurat), apoi media a 20 de apeluri
    async Task Masoara(string nume, Func<Task<long>> apel)
    {
        long octeti = await apel();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < Repetari; i++) octeti = await apel();
        sw.Stop();
        Console.WriteLine($"{nume,-20} {sw.Elapsed.TotalMilliseconds / Repetari,10:F2} ms {octeti,12:N0} octeți");
    }
}

// I8 
async Task CautareDocumente()
{
    while (true)
    {
        Console.Write("\nÎntrebare (Enter = ieșire): ");
        var query = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(query)) break;
        Console.Write("Sursa (regulament / carte / Enter = ambele): ");
        var source = Console.ReadLine();
        Console.Write("Câte fragmente (1–8, Enter = 3): ");
        int top = int.TryParse(Console.ReadLine(), out var k) ? k : 3;

        CallToolResult result = await mcp.CallToolAsync("search_documents",
            new Dictionary<string, object?> { ["query"] = query, ["source"] = source, ["top"] = top });

        if (result.IsError == true)
        {
            foreach (var b in result.Content.OfType<TextContentBlock>()) Console.WriteLine($"Eroare: {b.Text}");
            continue;
        }
        foreach (var block in result.Content.OfType<TextContentBlock>())
        {
            using var doc = JsonDocument.Parse(block.Text);
            int i = 1;
            foreach (var hit in doc.RootElement.EnumerateArray())
            {
                Console.WriteLine($"\n{i++}. [{Camp(hit, "score").GetDouble():F3}] " +
                                  $"{Camp(hit, "source")} · {Camp(hit, "title")}");
                Console.WriteLine($"   {Camp(hit, "text")}");
            }
        }
    }
}

// campul unui obiect JSON, indiferent de litere mari/mici (Score sau score)
static JsonElement Camp(JsonElement e, string name) =>
    e.EnumerateObject().First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

// Î8 · instrumentul comun de evaluare (folosit în proiect)
async Task Evaluare()
{
    Console.Write("Numele configurației (de ex. C1-sectiuni): ");
    var config = (Console.ReadLine() ?? "").Trim();
    if (config.Length == 0) config = "fara-nume";
    foreach (var c in Path.GetInvalidFileNameChars()) config = config.Replace(c, '-');

    var items = JsonSerializer.Deserialize<List<EvalItem>>(
        File.ReadAllText("eval.json"),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

    var rows = new List<EvalRow>();
    foreach (var it in items)
    {
        CallToolResult r = await mcp.CallToolAsync("search_documents",
            new Dictionary<string, object?> { ["query"] = it.Question, ["source"] = it.Source, ["top"] = 5 });
        int place = 0; double firstScore = 0; int i = 0;
        foreach (var block in r.Content.OfType<TextContentBlock>())
        {
            using var doc = JsonDocument.Parse(block.Text);
            foreach (var hit in doc.RootElement.EnumerateArray())
            {
                i++;
                if (i == 1) firstScore = Camp(hit, "score").GetDouble();
                var title = Camp(hit, "title").GetString() ?? "";
                if (place == 0 && title.StartsWith(it.Expected, StringComparison.OrdinalIgnoreCase)) place = i;
            }
        }
        rows.Add(new EvalRow(it.Question, it.Expected, place, Math.Round(firstScore, 3)));
        Console.WriteLine($"{(place == 0 ? "negăsit" : "locul " + place),-9} [{firstScore:F3}] {it.Question}");
    }

    double Recall(int k) => rows.Count == 0 ? 0 : Math.Round(rows.Count(x => x.Place > 0 && x.Place <= k) / (double)rows.Count, 3);
    var summary = new
    {
        configuration = config,
        timestampUtc = DateTime.UtcNow.ToString("o"),
        machine = Environment.MachineName,
        commit = GitCommit(),
        questions = rows.Count,
        recallAt1 = Recall(1),
        recallAt3 = Recall(3),
        recallAt5 = Recall(5),
        rows
    };
    Console.WriteLine($"\nrecall@1 = {summary.recallAt1} · recall@3 = {summary.recallAt3} · recall@5 = {summary.recallAt5}");

    Directory.CreateDirectory("results");
    var path = Path.Combine("results", $"{config}.json");
    File.WriteAllText(path, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Rezultatele au fost scrise în {Path.GetFullPath(path)}. Copiați fișierul în repository și comiteți-l.");
}

// hash-ul commit-ului curent (sau "necunoscut", dacă git nu este disponibil)
static string GitCommit()
{
    try
    {
        var psi = new ProcessStartInfo("git", "rev-parse --short HEAD")
        { RedirectStandardOutput = true, UseShellExecute = false };
        using var p = Process.Start(psi)!;
        var s = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return s.Length > 0 ? s : "necunoscut";
    }
    catch { return "necunoscut"; }
}

// M1
async Task Inspector()
{
    foreach (var t in tools)
    {
        Console.WriteLine($"\n== {t.Name}\n{t.Description}");
        Console.WriteLine(JsonSerializer.Serialize(t.JsonSchema,
            new JsonSerializerOptions { WriteIndented = true }));
    }

    Console.Write("\nCăutați în catalog (search_books): ");
    var query = Console.ReadLine() ?? "";
    CallToolResult result = await mcp.CallToolAsync("search_books",
        new Dictionary<string, object?> { ["query"] = query });

    Console.WriteLine($"IsError: {result.IsError}");
    foreach (var block in result.Content.OfType<TextContentBlock>())
        Console.WriteLine(block.Text);
}

// M2
async Task Agent()
{
    IChatClient chat = new ChatClientBuilder(
            new OpenAIClient(new ApiKeyCredential("ollama"),
                             new OpenAIClientOptions { Endpoint = new Uri(OllamaEndpoint) })
                .GetChatClient(Model)
                .AsIChatClient())
        .UseFunctionInvocation()
        .Build();

    List<ChatMessage> messages =
    [
        new(ChatRole.System,
            "Ești asistentul Bibliotecii FSEGA. Răspunzi în limba română. " +
            "Pentru orice informație despre cărți, cititori sau recomandări folosește tool-urile. " +
            "Nu inventa titluri, prețuri sau autori: dacă tool-urile nu întorc informația, spune că nu o ai. " +
            "Pentru reguli ale bibliotecii (împrumut, termene, penalități, program) folosește search_documents " +
            "și răspunde doar din fragmentele găsite, menționând secțiunea din regulament. " +
            "Dacă fragmentele nu conțin răspunsul, spune că regulamentul nu precizează.")
    ];
    var options = new ChatOptions { Tools = [.. tools] };

    Console.WriteLine($"Tool-uri disponibile: {string.Join(", ", tools.Select(t => t.Name))}");
    while (true)
    {
        Console.Write("\nTu: ");
        var question = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(question)) break;

        messages.Add(new(ChatRole.User, question));
        ChatResponse response = await chat.GetResponseAsync(messages, options);
        messages.AddMessages(response);

        foreach (var call in response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
        {
            var args = string.Join(", ", (call.Arguments ?? new Dictionary<string, object?>())
                .Select(a => $"{a.Key}={a.Value}"));
            Console.WriteLine($"  [tool] {call.Name}({args})");
        }
        Console.WriteLine($"Asistent: {response.Text}");
    }
}

// tipurile folosite de opțiunile 4 și 5 (declarațiile de tip stau după instrucțiunile de nivel superior)
record EvalItem(string Question, string? Source, string Expected);
record EvalRow(string Question, string Expected, int Place, double FirstScore);
record CarteDto(string Title, string Author, string Genre, double Price, int Year, string Description);   // Proiect Q5