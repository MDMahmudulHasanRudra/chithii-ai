FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY RudraAI.Api.csproj ./
RUN dotnet restore RudraAI.Api.csproj

COPY . .
RUN dotnet publish RudraAI.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# llama.cpp ships as prebuilt Linux binaries; the backend spawns llama-server as a child process.
ARG LLAMA_BUILD=b12242

RUN apt-get update \
    && apt-get install -y --no-install-recommends libgomp1 libcurl4 curl ca-certificates \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /opt/llama \
    && curl -fsSL -o /tmp/llama.tar.gz "https://github.com/ggml-org/llama.cpp/releases/download/${LLAMA_BUILD}/llama-${LLAMA_BUILD}-bin-ubuntu-x64.tar.gz" \
    && tar -xzf /tmp/llama.tar.gz -C /opt/llama --strip-components=1 \
    && rm /tmp/llama.tar.gz \
    && chmod +x /opt/llama/llama-server \
    && ln -sf /opt/llama/llama-server /usr/local/bin/llama-server \
    && llama-server --version 2>&1 | head -n 2

ENV PATH="/opt/llama:${PATH}" \
    LD_LIBRARY_PATH="/opt/llama" \
    ASPNETCORE_URLS="http://0.0.0.0:8080" \
    DOTNET_EnableDiagnostics="0"

WORKDIR /app
COPY --from=build /app ./

RUN mkdir -p /models /workspace /var/lib/rudraai/keys

EXPOSE 8080

HEALTHCHECK --interval=15s --timeout=5s --start-period=40s --retries=5 \
    CMD curl -fsS http://127.0.0.1:8080/health || exit 1

ENTRYPOINT ["dotnet", "RudraAI.Api.dll"]
