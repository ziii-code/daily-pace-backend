# syntax=docker/dockerfile:1
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG TARGETARCH
ARG NUGET_SOURCE=https://api.nuget.org/v3/index.json
WORKDIR /src

COPY Pace.Api/Pace.Api.csproj Pace.Api/
COPY Pace.Application/Pace.Application.csproj Pace.Application/
COPY Pace.Domain/Pace.Domain.csproj Pace.Domain/
COPY Pace.Infrastructure/Pace.Infrastructure.csproj Pace.Infrastructure/
RUN dotnet restore Pace.Api/Pace.Api.csproj --arch "$TARGETARCH" --source "$NUGET_SOURCE"

COPY Pace.Api/ Pace.Api/
COPY Pace.Application/ Pace.Application/
COPY Pace.Domain/ Pace.Domain/
COPY Pace.Infrastructure/ Pace.Infrastructure/
RUN dotnet publish Pace.Api/Pace.Api.csproj --configuration Release --arch "$TARGETARCH" \
    --no-restore --self-contained false -p:UseAppHost=false --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    FileStorage__RootPath=/data/uploads

RUN apt-get update \
    && apt-get install -y --no-install-recommends gosu \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -m 0700 -o app -g app /data/uploads

COPY --from=build /publish/ ./
COPY docker-entrypoint.sh /usr/local/bin/pace-entrypoint
RUN sed -i 's/\r$//' /usr/local/bin/pace-entrypoint && chmod 0555 /usr/local/bin/pace-entrypoint

EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["/usr/local/bin/pace-entrypoint"]
