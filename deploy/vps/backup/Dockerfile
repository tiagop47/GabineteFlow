# Backup agent: PostgreSQL client tools matching the server major version, OpenSSH (sftp) and age.
FROM postgres:18.7
RUN apt-get update \
    && apt-get install -y --no-install-recommends openssh-client age ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY agente.sh /usr/local/bin/gabineteflow-backup-agent
# Tolerate a Windows checkout (CRLF) of the script.
RUN sed -i 's/\r$//' /usr/local/bin/gabineteflow-backup-agent && chmod 755 /usr/local/bin/gabineteflow-backup-agent
# Root inside the container: it reads the installation .env and Data Protection keys it must back up.
ENTRYPOINT ["/usr/local/bin/gabineteflow-backup-agent"]
