"""Local-only audio demuxing for GENESIS and OMNISYNC."""
from contextlib import contextmanager
import os
from pathlib import Path
import stat

FORMATS = {".wav": "wav", ".mp3": "mp3", ".flac": "flac",
           ".m4a": "mov", ".aac": "aac", ".ogg": "ogg",
           ".opus": "ogg", ".wma": "asf"}
MAX_BYTES = 250 * 1024 * 1024


def deny_external_io(url, flags, options):
    raise PermissionError("External media references are not allowed")


@contextmanager
def open_local_audio(path):
    import av
    source = Path(path)
    demuxer = FORMATS.get(source.suffix.lower())
    if not demuxer:
        raise ValueError("Unsupported local audio format")
    source = source.resolve(strict=True)
    if os.name == "nt" and str(source).startswith("\\\\"):
        raise ValueError("Network media paths are not supported")
    # Keep one local regular-file handle for the entire demuxing operation.
    with source.open("rb") as stream:
        info = os.fstat(stream.fileno())
        if not stat.S_ISREG(info.st_mode) or not 0 < info.st_size <= MAX_BYTES:
            raise ValueError("Invalid local audio file")
        options = {"protocol_whitelist": "file"}
        if demuxer == "mov":
            options.update({"enable_drefs": "0", "use_absolute_path": "0"})
        with av.open(stream, mode="r", format=demuxer, options=options,
                     io_open=deny_external_io) as container:
            yield container
