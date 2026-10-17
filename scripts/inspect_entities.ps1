[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
[System.Net.ServicePointManager]::ServerCertificateValidationCallback = {$true}

# Let's inspect entities table schema using a query through a test endpoint or mysql connector if possible.
# Wait, can we execute a query through app or do we have a way to inspect?
# Let's check how XdReadAdapter connects.
