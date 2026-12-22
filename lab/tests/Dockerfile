# Builds the packages and tests with the SDK, then runs them with only the .NET runtime.
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /repo
COPY Directory.Build.props .
COPY src src
COPY tests tests
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    dotnet publish tests/Nulifyer.Kerberos.Tests -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS plain
COPY --from=build /app /app
ENV KERBEROS_LAB=1
ENTRYPOINT ["dotnet", "/app/Nulifyer.Kerberos.Tests.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine-extra AS extra
COPY --from=build /app /app
ENV KERBEROS_LAB=1
ENTRYPOINT ["dotnet", "/app/Nulifyer.Kerberos.Tests.dll"]
