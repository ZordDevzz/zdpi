using ZDPI.Service;

var builder = Host.CreateApplicationBuilder(args);

// Enable Windows Service lifecycle management
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ZDPI_Service";
});

builder.Services.AddHostedService<ZdpiServiceWorker>();

var host = builder.Build();
host.Run();
