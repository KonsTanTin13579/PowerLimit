FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY PowerLimit.Api.csproj ./
RUN dotnet restore PowerLimit.Api.csproj
COPY . ./
RUN dotnet publish PowerLimit.Api.csproj -c Release --no-restore -o /out -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
RUN apk add --no-cache krb5-libs
WORKDIR /app
COPY --from=build /out/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PowerLimit.Api.dll"]
