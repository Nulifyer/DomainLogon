FROM docker.io/library/debian:trixie-slim
RUN apt-get update && apt-get install -y --no-install-recommends 7zip wimtools xorriso && rm -rf /var/lib/apt/lists/*
COPY autounattend.xml bootstrap.ps1 build.sh /files/
ENTRYPOINT ["bash", "/files/build.sh"]
