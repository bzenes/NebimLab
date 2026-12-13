# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /source
COPY global.json ./
COPY src/NebimLab.Api/NebimLab.Api.csproj src/NebimLab.Api/
COPY src/NebimLab.Application/NebimLab.Application.csproj src/NebimLab.Application/
COPY src/NebimLab.Domain/NebimLab.Domain.csproj src/NebimLab.Domain/
RUN dotnet restore src/NebimLab.Api/NebimLab.Api.csproj
COPY src/ src/
RUN dotnet publish src/NebimLab.Api/NebimLab.Api.csproj -c Release --no-restore -o /out/app -p:UseAppHost=false

FROM build AS migration-build
RUN dotnet tool install dotnet-ef --version 10.0.15 --tool-path /tools
RUN mkdir -p /out/migrate && \
    ConnectionStrings__DefaultConnection='Server=localhost,1;Database=NebimLabBundleDesign;Integrated Security=True' \
    /tools/dotnet-ef migrations bundle --project src/NebimLab.Api --startup-project src/NebimLab.Api \
    --configuration Release --no-build --output /out/migrate/efbundle

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
WORKDIR /app
COPY --from=build /out/app/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "NebimLab.Api.dll"]

FROM runtime AS api
ENV Deployment__Role=Api

FROM runtime AS worker
ENV Deployment__Role=Worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS migrator
WORKDIR /app
COPY --from=build /out/app/appsettings.json ./
COPY --from=migration-build --chmod=755 /out/migrate/efbundle ./
USER $APP_UID
ENTRYPOINT ["./efbundle"]
