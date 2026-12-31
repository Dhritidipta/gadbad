using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using Gadbad;
using Gadbad.Run;
using Microsoft.AspNetCore.Connections;

if (args is ["run", .. var rest])
{
    return await RunCommand.ExecuteAsync(rest, Console.Out, Console.Error);
}

Options options;
WebApplication app;
try
{
    options = Options.Parse(args);
    app = GadbadApp.Build(options);
    await app.StartAsync();
}
catch (Exception error) when (error is IOException { InnerException: AddressInUseException } or SocketException)
{
    Console.Error.WriteLine($"Could not open a port. {error.Message}");
    Console.Error.WriteLine("Is Gadbad already running? To use other ports: --port 5100 --proxy-port 5200 --demo-port 5300");
    return 1;
}
catch (Exception error) when (error is ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

var addresses = options.Addresses;
Console.WriteLine($"""

      Gadbad is ready to make trouble.

      Dashboard   {addresses.Dashboard}
      Proxy       {addresses.Proxy}   (point your app here)
      Saved in    {options.Data}

      Press Ctrl+C to stop.

    """);

if (!options.NoOpen)
{
    OpenBrowser(addresses.Dashboard);
}

await app.WaitForShutdownAsync();
return 0;

static void OpenBrowser(string url)
{
    try
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
    catch (Exception error) when (error is Win32Exception or PlatformNotSupportedException or FileNotFoundException)
    {
        // No browser here. The address is in the console.
    }
}
