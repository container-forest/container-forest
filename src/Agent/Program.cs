using ContainerForest.Agent;
using ContainerForest.Agent.SystemUpdates;

// The same image runs the self-update's helper container (ADR-0027).
if (args is [UpdateHelper.Command, var planPath])
{
    return await UpdateHelper.RunFromCommandLineAsync(planPath);
}

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddEnvironmentVariables(prefix: "CF_");
builder.Services.AddAgent(builder.Configuration);

var host = builder.Build();
host.Run();
return 0;
