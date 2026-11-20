"""Extract the fixed backup format into an empty, private work directory."""

import shutil
import sys
import tarfile
from pathlib import Path, PurePosixPath


def extract(destination):
    required = {"instance", "cliente.env", "data-protection.pfx", "database.dump"}
    seen = set()
    with tarfile.open(fileobj=sys.stdin.buffer, mode="r|gz") as archive:
        for entry in archive:
            path = PurePosixPath(entry.name)
            if (
                not path.parts
                or path.is_absolute()
                or "\\" in entry.name
                or ":" in entry.name
                or "\x00" in entry.name
                or ".." in path.parts
                or path in seen
                or path.parts[0] not in required | {"keys"}
                or (path.parts[0] in required and (len(path.parts) != 1 or not entry.isfile()))
                or (path == PurePosixPath("keys") and not entry.isdir())
                or not (entry.isdir() or entry.isfile())
            ):
                raise ValueError("invalid archive entry")
            seen.add(path)
            target = destination.joinpath(*path.parts)
            if entry.isdir():
                target.mkdir(parents=True, exist_ok=True, mode=0o700)
            else:
                target.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
                with archive.extractfile(entry) as source, target.open("xb") as output:
                    shutil.copyfileobj(source, output)

    if not required | {"keys"} <= {str(path) for path in seen}:
        raise ValueError("incomplete archive")
    # Consume the input to EOF so the sender can finish validating age authentication.
    while sys.stdin.buffer.read(1024 * 1024):
        pass


if __name__ == "__main__":
    try:
        extract(Path(sys.argv[1]))
    except (ValueError, tarfile.TarError, OSError) as error:
        print(f"Erro ao extrair cópia: {error}", file=sys.stderr)
        sys.exit(1)
