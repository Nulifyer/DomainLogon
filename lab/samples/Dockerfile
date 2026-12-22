# Runs the sample apps as they would run in production: built with the SDK, run on an Alpine runtime image.
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /repo
COPY Directory.Build.props README.md ./
COPY src src
COPY samples samples
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    dotnet publish samples/Web -c Release -o /web && dotnet publish samples/Job/ImportOrders.cs -c Release -o /job && cp samples/Job/appsettings.json /job/

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine-extra AS web
WORKDIR /app
COPY --from=build /web .
ENTRYPOINT ["dotnet", "Web.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine-extra AS job
WORKDIR /app
COPY --from=build /job .
ENTRYPOINT ["dotnet", "ImportOrders.dll"]
