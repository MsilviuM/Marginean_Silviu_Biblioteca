using Grpc.Core;
using Biblioteca.Catalog;

public class CatalogGrpcService : CatalogService.CatalogServiceBase
{
    // Cele 10.000 de cărți, citite o singură dată din CSV
    public static readonly List<BookMsg> Carti = File.ReadLines("Proiect_date/carti_10000.csv")
        .Skip(1)
        .Select(line => line.Split(',', 7))   // descrierea (cu virgule) rămâne în ultima bucată
        .Select(f => new BookMsg
        {
            Title = f[0],
            Author = f[1] + " " + f[2],
            Genre = f[3],
            Price = double.Parse(f[4]),
            Year = int.Parse(f[5]),
            Description = f[6].Trim('"', '\r')
        })
        .ToList();

    // C2: toate cărțile într-un singur mesaj
    public override Task<BooksReply> GetBooks(BooksRequest request, ServerCallContext context)
    {
        var reply = new BooksReply();
        reply.Books.AddRange(Carti.Take(request.Count));
        return Task.FromResult(reply);
    }

    // C3: cărțile trimise una câte una
    public override async Task StreamBooks(BooksRequest request,
        IServerStreamWriter<BookMsg> stream, ServerCallContext context)
    {
        foreach (var carte in Carti.Take(request.Count))
            await stream.WriteAsync(carte);
    }
}