FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY probe.csproj .
RUN dotnet restore
COPY Program.cs .
RUN dotnet publish -c Release -o /app
FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS stock
COPY --from=build /app /app
ENTRYPOINT ["dotnet","/app/probe.dll"]
FROM stock AS icu
COPY --from=build /usr/lib/libicudata.so.* /usr/lib/libicui18n.so.* /usr/lib/libicuuc.so.* /usr/lib/
COPY --from=build /usr/share/icu /usr/share/icu
FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine-extra AS extra
COPY --from=build /app /app
ENTRYPOINT ["dotnet","/app/probe.dll"]
