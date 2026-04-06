# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy solution and project files first for layer caching
COPY Postia.slnx ./
COPY src/Postia.Core/Postia.Core.csproj src/Postia.Core/
COPY src/Postia.Agents/Postia.Agents.csproj src/Postia.Agents/
COPY src/Postia.Web/Postia.Web/Postia.Web.csproj src/Postia.Web/Postia.Web/
COPY src/Postia.Web/Postia.Web.Client/Postia.Web.Client.csproj src/Postia.Web/Postia.Web.Client/

RUN dotnet restore src/Postia.Web/Postia.Web/Postia.Web.csproj

# Copy remaining source and publish
COPY . .
RUN dotnet publish src/Postia.Web/Postia.Web/Postia.Web.csproj \
    -c Release \
    -o /app/publish

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Create data directories
RUN mkdir -p /data/posts /data/keys

COPY --from=build /app/publish .

# Posts are stored in /data/posts, Data Protection keys in /data/keys
ENV Postia__PostsFolder=/data/posts
ENV Postia__KeysFolder=/data/keys

# Expose HTTP port
EXPOSE 8080

ENTRYPOINT ["dotnet", "Postia.Web.dll"]
