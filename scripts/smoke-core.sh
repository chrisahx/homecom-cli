#!/usr/bin/env bash
# Pack Core (optionally), then restore it with no CLI package or shared NuGet cache.
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT
version=${1:-0.1.0-smoke}
packages=${2:-"$temp/packages"}
mkdir -p "$packages"
packages=$(cd -- "$packages" && pwd)
if [[ ! -f "$packages/HomeCom.Core.$version.nupkg" ]]; then
  dotnet pack "$root/src/HomeCom.Core/HomeCom.Core.csproj" -c Release -o "$packages" -p:Version="$version"
fi
mkdir "$temp/source"
cp "$packages/HomeCom.Core.$version.nupkg" "$temp/source/"
export NUGET_PACKAGES="$temp/cache"
dotnet new console -f net10.0 -o "$temp/consumer" --no-restore
dotnet add "$temp/consumer/consumer.csproj" package HomeCom.Core --version "$version" --no-restore
cat > "$temp/consumer/Program.cs" <<'CS'
using System.Net;
using HomeCom.Core;

using var http = new HttpClient(new FakeApi());
var client = new HomeComClient(http, new TestToken());
var page = await client.ListGatewaysAsync();
ResourceSnapshot bulk = await client.ReadBulkAsync("synthetic", ["/system/info"]);
CircuitDiscoveryResult circuits = await client.DiscoverCircuitsAsync("synthetic");
HomeComStatus status = await client.ReadStatusAsync("synthetic");
ResourceSnapshot info = await client.ReadInfoAsync("synthetic");
HomeComSettings settings = await client.ReadSettingsAsync("synthetic", new SettingsReadOptions("heat-source"));
IReadOnlyList<SettingReading> readings = settings.Settings;
IReadOnlyList<SettingsSchedule> schedules = settings.SelectedPrograms;
IReadOnlyList<SettingsNotice> notices = settings.Notices;
IReadOnlyList<SettingsGroup> groups = settings.Groups;
EnergyResult energy = await client.ReadEnergyAsync("synthetic", EnergyPeriod.Create(date: "2026-12-09"));
return page.GetArrayLength() == 0 && bulk.Resources.Count == 1 && circuits.Circuits.Count == 0
    && status.Snapshot.Resources.Count > 0 && info.Resources.Count == 2 && energy.Series.Count > 0
    && settings.GatewayId == "synthetic" && readings.Count == 2 && schedules.Count == 0 && notices.Count > 0 && groups.Count == 1
    && HomeComClient.ResourceCatalogue.Count > 0 ? 0 : 1;

sealed class TestToken : IHomeComTokenProvider
{
    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult("mock");
    public ValueTask<string> RenewAccessTokenAsync(string rejectedAccessToken, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected refresh.");
}

sealed class FakeApi : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri?.AbsolutePath is not ("/pointt-api/api/v1/gateways/" or "/pointt-api/api/v1/bulk") ||
            request.Headers.Authorization?.Parameter != "mock")
            throw new InvalidOperationException("Unexpected request.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                []
                """)
        });
    }
}
CS
dotnet restore "$temp/consumer/consumer.csproj" --source "$temp/source"
dotnet run --project "$temp/consumer/consumer.csproj" --no-restore
