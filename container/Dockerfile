FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /repo
COPY . .
RUN test -f container/assets/persona.md && test -f container/assets/appearance.md && test -d container/assets/ui || { echo "container/assets is empty, run: sh container/run.sh prepare"; exit 1; }
RUN dotnet publish src/Cinder.Host -c Release -r linux-x64 --self-contained false -o /out -p:DebugType=none
RUN mkdir -p /out/seed \
 && for f in persona.md appearance.md look.txt desktop_apps.json; do if [ -f "container/assets/$f" ]; then cp "container/assets/$f" /out/seed/; fi; done \
 && cp -r container/assets/ui /out/ui \
 && rm -rf /out/ui/site \
 && cp -r ui/site /out/ui/site

FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:10.0 AS dave
ARG DAVE_URL=https://github.com/discord/libdave/releases/download/v1.2.1%2Fcpp/libdave-Linux-X64-boringssl.zip
ARG DAVE_SHA256=7fdf10a7df894406291463130a322c04d7de58085b602500866a11874e8907b4
WORKDIR /dave
RUN apt-get update && apt-get install -y --no-install-recommends unzip && rm -rf /var/lib/apt/lists/*
RUN curl -fsSL --retry 3 -o dave.zip "$DAVE_URL" \
 && echo "$DAVE_SHA256  dave.zip" | sha256sum -c - \
 && unzip -j dave.zip lib/libdave.so \
 && chmod 644 libdave.so

FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ffmpeg libopus0 procps \
 && rm -rf /var/lib/apt/lists/* \
 && mkdir -p /cinder/data \
 && chown -R "$APP_UID:$APP_UID" /cinder
COPY --from=build /out /app
COPY --from=dave /dave/libdave.so /app/libdave.so
COPY container/entrypoint.sh container/healthcheck.sh container/unquote.sh /usr/local/bin/
RUN ln -s /usr/lib/x86_64-linux-gnu/libopus.so.0 /app/libopus.so
ENV HOME=/cinder
WORKDIR /cinder
USER $APP_UID
EXPOSE 8088
STOPSIGNAL SIGTERM
HEALTHCHECK --interval=30s --timeout=6s --start-period=60s --retries=3 CMD ["healthcheck.sh"]
ENTRYPOINT ["entrypoint.sh"]
