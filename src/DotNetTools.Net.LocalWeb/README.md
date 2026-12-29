# DotNetTools.Net.LocalWeb

Runs the website on your own machine. It is not part of the published site.

```powershell
cd src
dotnet script build.csx -- --site-only                               # after changing the site or our .NET libraries
dotnet run --project DotNetTools.Net.LocalWeb       # add -- 9000 for another port than 8080
```

It prints addresses to try. In Visual Studio, make it the startup project and press F5. That doesn't rebuild the site, so run `build.csx` first.

## What it does

The site can't be opened from disk, so this small ASP.NET Core server:

- serves `artifacts/site`, and test apps from `artifacts/apps` under `/apps`,
- sends the two headers that .NET threads need, and
- answers `/tools/...` with `index.html`.

On the real site, `staticwebapp.config.json` in [Web](../DotNetTools.Net.Web) does the last two, so change both together. The [tests](../DotNetTools.Net.Tests) use this server too.

## Trying your own app

Publish it into `artifacts/apps`:

```powershell
dotnet publish path/to/MyApp.csproj -c Release -o ../artifacts/apps/mine/MyApp
```

Then open `http://127.0.0.1:8080/?app=/apps/mine/MyApp/MyApp.dll`. The app must target .NET 11 or earlier.
