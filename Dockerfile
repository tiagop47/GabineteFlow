FROM node:24.21.0-bookworm-slim AS frontend
WORKDIR /web
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --ignore-scripts --no-audit --no-fund
COPY frontend/ ./
COPY backend/src/Hosts/GabineteFlow.Admin.Api/Pages/ /backend/src/Hosts/GabineteFlow.Admin.Api/Pages/
ARG DEPLOY_REVISION=development
RUN DEPLOY_REVISION=$DEPLOY_REVISION npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /source/backend
COPY backend/ ./
RUN dotnet publish src/Hosts/GabineteFlow.Api/GabineteFlow.Api.csproj -c Release --no-self-contained -p:UseAppHost=false -o /publish --nologo
COPY --from=frontend /web/dist/web/browser/ /publish/wwwroot/

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16 AS runtime
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=8080
COPY --from=build --chown=app:app /publish/ ./
RUN mkdir -p /data/keys && chown app:app /data/keys
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "GabineteFlow.Api.dll"]
