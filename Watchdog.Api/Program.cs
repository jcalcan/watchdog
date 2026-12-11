using Watchdog.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// EF Core (Npgsql). The connection comes from DATABASE_URL (a connection URI,
// parsed into an Npgsql connection string). Provider selection lives in
// AddWatchdogInfrastructure so tests can swap in SQLite.
var databaseUrl = builder.Configuration["DATABASE_URL"]
    ?? Environment.GetEnvironmentVariable("DATABASE_URL");
if (!string.IsNullOrWhiteSpace(databaseUrl))
{
    builder.Services.AddWatchdogInfrastructure(databaseUrl);
}
else
{
    // No database configured (e.g. design time or minimal local run): register the
    // provider-agnostic services so the app still composes.
    builder.Services.AddWatchdogCore();
}

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.Run();
