<#
.SYNOPSIS
    Runs the NFR performance suite (Tests/Template.Performance.Tests) inside Docker, next to its database.

.DESCRIPTION
    On Windows with Docker Desktop every database round trip of a test process crosses the published port, which is
    slower than Docker's own network and pauses for tens of milliseconds. A command makes many round trips, so the suite
    exceeds its budgets there although the system meets them. This script runs the same tests in the .NET SDK image that
    builds the WebApi (same digest), where PostgreSQL and RabbitMQ are reached directly, as in the Compose stack.

    The working tree is mounted read-only and copied inside the container, so local bin/obj folders are untouched and
    uncommitted changes are measured. The container gets the Docker socket, because the tests start their own disposable
    PostgreSQL and RabbitMQ. The SDK container removes itself; the named volume template-performance-nuget keeps the
    downloaded packages for the next run. Close other heavy programs first: the budgets are times.

    Results: artifacts/validation/performance/<RunId>/results.md. The exit code is the one of `dotnet test`.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$results = Join-Path $repositoryRoot 'artifacts\validation\performance'
New-Item -ItemType Directory -Force -Path $results | Out-Null

$dockerfile = Get-Content -Raw -LiteralPath (Join-Path $repositoryRoot 'Src\Presentation\Template.WebApi\Dockerfile')
if ($dockerfile -notmatch '(?m)^FROM\s+(mcr\.microsoft\.com/dotnet/sdk:\S+@sha256:[0-9a-f]{64})') {
    throw 'The pinned .NET SDK image was not found in the WebApi Dockerfile.'
}
$image = $Matches[1]

# Test containers are disposed by the suite; Testcontainers' own cleaner cannot be reached from inside a container here.
$steps = @(
    'set -eo pipefail',
    'mkdir -p /work',
    'cd /repo',
    'tar -cf - --exclude=bin --exclude=obj --exclude=node_modules Src Tests Directory.Packages.props global.json TemplateCleanArchitecture.App.slnf | tar -xf - -C /work',
    'mkdir -p /work/artifacts/validation',
    'ln -s /results /work/artifacts/validation/performance',
    'cd /work',
    'dotnet test Tests/Template.Performance.Tests/Template.Performance.Tests.csproj --verbosity quiet'
) -join '; '

$before = @(Get-ChildItem -LiteralPath $results -Directory | Select-Object -ExpandProperty Name)
docker run --rm `
    --volume "${repositoryRoot}:/repo:ro" `
    --volume "${results}:/results" `
    --volume 'template-performance-nuget:/root/.nuget/packages' `
    --volume '//var/run/docker.sock:/var/run/docker.sock' `
    --env TEMPLATE_PERFORMANCE_CONTAINER_NETWORK=true `
    --env TESTCONTAINERS_RYUK_DISABLED=true `
    --env DOTNET_CLI_TELEMETRY_OPTOUT=true `
    --env DOTNET_NOLOGO=true `
    $image bash -c $steps
$exitCode = $LASTEXITCODE

$run = Get-ChildItem -LiteralPath $results -Directory | Where-Object { $before -notcontains $_.Name } | Sort-Object Name | Select-Object -Last 1
if ($run) {
    Get-Content -LiteralPath (Join-Path $run.FullName 'results.md') -Encoding UTF8 | Where-Object { $_ -match '^\|' }
    Write-Output "Results: artifacts\validation\performance\$($run.Name)\results.md"
}
exit $exitCode
