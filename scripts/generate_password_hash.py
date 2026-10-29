"""Gera PasswordHash compatível com ASP.NET Core Identity V3.

Executar: python scripts/generate_password_hash.py
Usa apenas a biblioteca padrão. Não altera a base de dados.
"""

import base64
import getpass
import hashlib
import secrets
import struct


def hash_password(password: str) -> str:
    """Identity V3: PBKDF2-HMAC-SHA512, 100 000 iterações, salt aleatório."""
    salt = secrets.token_bytes(16)
    iterations = 100_000
    subkey = hashlib.pbkdf2_hmac(
        "sha512", password.encode("utf-8"), salt, iterations, dklen=32
    )
    # Marcador V3, PRF SHA512 (2), iterações e tamanho do salt em big endian.
    payload = b"\x01" + struct.pack(">III", 2, iterations, len(salt)) + salt + subkey
    return base64.b64encode(payload).decode("ascii")


def main() -> None:
    password = getpass.getpass("Palavra-passe: ")
    if not password:
        raise SystemExit("A palavra-passe não pode estar vazia.")
    if password != getpass.getpass("Confirmar palavra-passe: "):
        raise SystemExit("As palavras-passe não coincidem.")
    print(hash_password(password))


if __name__ == "__main__":
    main()
