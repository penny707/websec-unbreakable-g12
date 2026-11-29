using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;
using OpenFga.Sdk.Client;
using OpenFga.Sdk.Client.Model;
using OpenFga.Sdk.Configuration;
using Unbreakable.Data;
using Unbreakable.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<UnbreakableContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Unbreakable")));

builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

// Wie ben je? Dat staat in het access token van Keycloak. De API controleert het token.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Metadata en publieke sleutels intern ophalen, rechtstreeks bij de container van Keycloak.
        options.MetadataAddress = "http://keycloak:8080/auth/realms/unbreakable/.well-known/openid-configuration";
        options.RequireHttpsMetadata = false;
        // Claimnamen houden zoals in het token, bv. preferred_username.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = "https://g12.ipv6.thelastgym.be/auth/realms/unbreakable",
            ValidAudience = "unbreakable-api",
            ValidAlgorithms = new[] { SecurityAlgorithms.RsaSha256 },
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
builder.Services.AddAuthorization();

// Wat mag je? Dat beslist OpenFGA, de PDP. De API (PEP) stelt enkel de vraag.
builder.Services.AddSingleton(new OpenFgaClient(new ClientConfiguration
{
    ApiUrl = builder.Configuration["OpenFga:ApiUrl"],
    StoreId = builder.Configuration["OpenFga:StoreId"],
    AuthorizationModelId = builder.Configuration["OpenFga:ModelId"],
    Credentials = new Credentials
    {
        Method = CredentialsMethod.ApiToken,
        Config = new CredentialsConfig { ApiToken = builder.Configuration["OpenFga:ApiToken"] },
    },
}));

var app = builder.Build();

// Databank aanmaken en vullen met voorbeeldberichten.
// De databank kan iets later opstarten dan de app, dus we proberen een paar keer.
using (var scope = app.Services.CreateScope())
{
    var context = scope.ServiceProvider.GetRequiredService<UnbreakableContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    for (var attempt = 1; attempt <= 30; attempt++)
    {
        try
        {
            context.Database.EnsureCreated();
            break;
        }
        catch (Exception ex) when (attempt < 30)
        {
            logger.LogWarning("Databank nog niet bereikbaar ({Error}), poging {Attempt}", ex.Message, attempt);
            Thread.Sleep(2000);
        }
    }
}

app.UseDeveloperExceptionPage();
app.UseCors();

// De SPA: index.html, JavaScript en CSS uit wwwroot.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => "ok");

// De API. Enkel met een geldig access token.
var api = app.MapGroup("/api").RequireAuthorization();

api.MapGet("/users", async (UnbreakableContext db) =>
{
    var senders = await db.Messages.Select(m => m.Sender).Distinct().ToListAsync();
    var recipients = await db.Messages.Select(m => m.Recipient).Distinct().ToListAsync();
    return Results.Ok(senders.Union(recipients).OrderBy(name => name).ToList());
});

api.MapGet("/messages", async (HttpRequest request, UnbreakableContext db, OpenFgaClient fga) =>
{
    // Welke berichten je ziet, beslist OpenFGA (ListObjects).
    var ids = await ReadableMessageIds(fga, CurrentUser(request));
    var inbox = db.Messages.Where(m => ids.Contains(m.Id));

    // Zoekfilter "van wie", binnen wat je al mag zien. Geen toegangsregel.
    var from = request.Query["from"].ToString();
    if (!string.IsNullOrEmpty(from))
    {
        inbox = inbox.Where(m => m.Sender == from);
    }

    return Results.Ok(await inbox.OrderByDescending(m => m.SentAt).ToListAsync());
});

api.MapGet("/messages/export", async (HttpRequest request, UnbreakableContext db, OpenFgaClient fga) =>
{
    var ids = await ReadableMessageIds(fga, CurrentUser(request));
    var messages = await db.Messages
        .Where(m => ids.Contains(m.Id))
        .OrderBy(m => m.SentAt)
        .ToListAsync();

    return Results.Text(JsonConvert.SerializeObject(messages, Formatting.Indented), "application/json");
});

api.MapGet("/messages/{id:int}", async (int id, HttpRequest request, UnbreakableContext db, OpenFgaClient fga) =>
{
    if (!await IsAllowed(fga, CurrentUser(request), "can_read", id))
    {
        return Results.Forbid();
    }

    var message = await db.Messages.FindAsync(id);
    return message == null ? Results.NotFound() : Results.Ok(message);
});

api.MapPost("/messages", async (Message message, HttpRequest request, UnbreakableContext db, OpenFgaClient fga) =>
{
    // De afzender ben jij, volgens het token. Wat in de body staat, telt niet.
    message.Sender = CurrentUser(request);
    // Keycloak bewaart gebruikersnamen in kleine letters.
    message.Recipient = message.Recipient?.Trim().ToLowerInvariant();

    message.Id = 0;
    message.SentAt = DateTime.UtcNow;

    db.Messages.Add(message);
    await db.SaveChangesAsync();

    // Afzender en ontvanger als tuples naar OpenFGA, in een keer.
    try
    {
        await fga.Write(new ClientWriteRequest
        {
            Writes = new List<ClientTupleKey>
            {
                new() { User = "user:" + message.Sender, Relation = "sender", Object = "message:" + message.Id },
                new() { User = "user:" + message.Recipient, Relation = "recipient", Object = "message:" + message.Id },
            },
        });
    }
    catch
    {
        // Zonder tuples kan niemand het bericht lezen of verwijderen: bericht terugdraaien.
        db.Messages.Remove(message);
        await db.SaveChangesAsync();
        throw;
    }

    return Results.Created($"/api/messages/{message.Id}", message);
});

api.MapDelete("/messages/{id:int}", async (int id, HttpRequest request, UnbreakableContext db, OpenFgaClient fga) =>
{
    if (!await IsAllowed(fga, CurrentUser(request), "can_delete", id))
    {
        return Results.Forbid();
    }

    var message = await db.Messages.FindAsync(id);
    if (message == null)
    {
        return Results.NotFound();
    }

    db.Messages.Remove(message);
    await db.SaveChangesAsync();

    // Ook de tuples weg, anders blijven er rechten op een bericht dat niet meer bestaat.
    await fga.Write(new ClientWriteRequest
    {
        Deletes = new List<ClientTupleKeyWithoutCondition>
        {
            new() { User = "user:" + message.Sender, Relation = "sender", Object = "message:" + message.Id },
            new() { User = "user:" + message.Recipient, Relation = "recipient", Object = "message:" + message.Id },
        },
    });

    return Results.NoContent();
});

app.Run();

static string CurrentUser(HttpRequest request)
{
    return request.HttpContext.User.FindFirst("preferred_username")?.Value ?? "";
}

// Vraag aan OpenFGA: mag deze gebruiker dit met dit bericht? Geen antwoord = fout = geweigerd (fail closed).
static async Task<bool> IsAllowed(OpenFgaClient fga, string user, string relation, int id)
{
    var response = await fga.Check(new ClientCheckRequest
    {
        User = "user:" + user,
        Relation = relation,
        Object = "message:" + id,
    });
    return response.Allowed == true;
}

// Vraag aan OpenFGA: welke berichten mag deze gebruiker lezen?
static async Task<List<int>> ReadableMessageIds(OpenFgaClient fga, string user)
{
    var response = await fga.ListObjects(new ClientListObjectsRequest
    {
        User = "user:" + user,
        Relation = "can_read",
        Type = "message",
    });
    return response.Objects.Select(o => int.Parse(o["message:".Length..])).ToList();
}
