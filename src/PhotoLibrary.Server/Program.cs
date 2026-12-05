using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.AddPhotoLibraryConfiguration(args);
builder.Services.AddPhotoLibraryStorage();

var app = builder.Build();

await app.RunAsync();

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
