# Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN rm -f global.json && dotnet publish ./samples/applications/SnapVault/SnapVault.csproj -c Release -p:NuGetAudit=false -o /out

# Run
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN mkdir -p /app/.koan
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:5086
EXPOSE 5086
ENTRYPOINT ["dotnet", "SnapVault.dll"]
