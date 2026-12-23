# Phase 31 (ADR-0003): the WorkflowFunctions host on the official Azure Functions 4.x .NET isolated image for .NET 10
# (host 4.1056.260.0, .NET runtime 10.0.16, repinned 2026-12-23), pinned by digest. It listens on port 80 inside the private Compose network only;
# no port is published and the internal HTTP boundary requires the shared key.
FROM mcr.microsoft.com/azure-functions/dotnet-isolated:4-dotnet-isolated10.0@sha256:31ff29f4449ac41910206dbf9c3b268c0207aa264d0317641c20f3abc4277472 AS base

FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["global.json", "Directory.Packages.props", "./"]
COPY ["Src/Functions/Template.WorkflowFunctions/Template.WorkflowFunctions.csproj", "Src/Functions/Template.WorkflowFunctions/"]
COPY ["Src/Core/Template.Application/Template.Application.csproj", "Src/Core/Template.Application/"]
COPY ["Src/Core/Template.Domain/Template.Domain.csproj", "Src/Core/Template.Domain/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Identity/Template.Infrastructure.Identity.csproj", "Src/Infrastructure/Template.Infrastructure.Identity/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Persistence/Template.Infrastructure.Persistence.csproj", "Src/Infrastructure/Template.Infrastructure.Persistence/"]
RUN dotnet restore "Src/Functions/Template.WorkflowFunctions/Template.WorkflowFunctions.csproj"
COPY . .
WORKDIR "/src/Src/Functions/Template.WorkflowFunctions"
RUN dotnet publish "Template.WorkflowFunctions.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
ENV AzureWebJobsScriptRoot=/home/site/wwwroot \
    AzureFunctionsJobHost__Logging__Console__IsEnabled=true \
    FUNCTIONS_WORKER_RUNTIME=dotnet-isolated \
    # The Durable client binding needs a host name outside Azure; it is the container's own address, never published.
    WEBSITE_HOSTNAME=localhost:80
COPY --from=build /app/publish /home/site/wwwroot
