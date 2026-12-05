using PhotoLibrary.Server.Configuration;

var builder = WebApplication.CreateBuilder(args);

builder.AddPhotoLibraryConfiguration(args);

var app = builder.Build();

await app.RunAsync();

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
