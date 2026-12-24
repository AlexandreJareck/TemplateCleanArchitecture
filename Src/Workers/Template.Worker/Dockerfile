FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["global.json", "Directory.Packages.props", "./"]
COPY ["Src/Workers/Template.Worker/Template.Worker.csproj", "Src/Workers/Template.Worker/"]
COPY ["Src/Core/Template.Application/Template.Application.csproj", "Src/Core/Template.Application/"]
COPY ["Src/Core/Template.Domain/Template.Domain.csproj", "Src/Core/Template.Domain/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Email/Template.Infrastructure.Email.csproj", "Src/Infrastructure/Template.Infrastructure.Email/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Files/Template.Infrastructure.Files.csproj", "Src/Infrastructure/Template.Infrastructure.Files/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Identity/Template.Infrastructure.Identity.csproj", "Src/Infrastructure/Template.Infrastructure.Identity/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Integrations/Template.Infrastructure.Integrations.csproj", "Src/Infrastructure/Template.Infrastructure.Integrations/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Messaging/Template.Infrastructure.Messaging.csproj", "Src/Infrastructure/Template.Infrastructure.Messaging/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Persistence/Template.Infrastructure.Persistence.csproj", "Src/Infrastructure/Template.Infrastructure.Persistence/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Reporting/Template.Infrastructure.Reporting.csproj", "Src/Infrastructure/Template.Infrastructure.Reporting/"]
COPY ["Src/Infrastructure/Template.Infrastructure.Workflow/Template.Infrastructure.Workflow.csproj", "Src/Infrastructure/Template.Infrastructure.Workflow/"]
RUN dotnet restore "Src/Workers/Template.Worker/Template.Worker.csproj"
COPY . .
WORKDIR "/src/Src/Workers/Template.Worker"
# PlaywrightPlatform=linux copies only the Linux Node driver of Microsoft.Playwright into the output.
RUN dotnet publish "Template.Worker.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false /p:PlaywrightPlatform=linux

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
# Phase 30 (D23-5): the headless Chromium shell pinned by Microsoft.Playwright 1.64.1 (browser revision 1248) and its OS
# dependencies, installed by the package's own driver at build time into a read-only shared path; the process runs non-root,
# so the driver (published with owner-only execute permission) and the browser are made readable and executable by everyone.
USER root
ENV PLAYWRIGHT_BROWSERS_PATH=/ms-playwright
RUN /app/.playwright/node/linux-x64/node /app/.playwright/package/cli.js install --with-deps --only-shell chromium \
    && rm -rf /var/lib/apt/lists/* \
    && chmod -R a+rX /ms-playwright /app/.playwright
USER $APP_UID
ENTRYPOINT ["dotnet", "Template.Worker.dll"]
