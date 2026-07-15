FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo

COPY IncidentTimeline.slnx ./
COPY src/IncidentTimeline.Core/IncidentTimeline.Core.csproj src/IncidentTimeline.Core/
COPY src/IncidentTimeline.Connectors/IncidentTimeline.Connectors.csproj src/IncidentTimeline.Connectors/
COPY src/IncidentTimeline.Ingestion/IncidentTimeline.Ingestion.csproj src/IncidentTimeline.Ingestion/
COPY src/IncidentTimeline.Normalization/IncidentTimeline.Normalization.csproj src/IncidentTimeline.Normalization/
COPY src/IncidentTimeline.Reconstruction/IncidentTimeline.Reconstruction.csproj src/IncidentTimeline.Reconstruction/
COPY src/IncidentTimeline.Sanitization/IncidentTimeline.Sanitization.csproj src/IncidentTimeline.Sanitization/
COPY src/IncidentTimeline.Api/IncidentTimeline.Api.csproj src/IncidentTimeline.Api/

RUN dotnet restore src/IncidentTimeline.Api/IncidentTimeline.Api.csproj

COPY src/ src/

RUN dotnet publish src/IncidentTimeline.Api/IncidentTimeline.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

EXPOSE 8080
ENTRYPOINT ["dotnet", "IncidentTimeline.Api.dll"]
