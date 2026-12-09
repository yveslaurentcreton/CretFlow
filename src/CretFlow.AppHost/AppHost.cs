var builder = DistributedApplication.CreateBuilder(args);

builder.AddDotnetProject("api", "../CretFlow.Api/CretFlow.Api.csproj");

builder.Build().Run();
