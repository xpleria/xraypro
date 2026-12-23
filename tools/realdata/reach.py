"""Which addresses of the map's publisher answer from here? Connects only; loads nothing but one header."""
import socket
import ssl
import time

HOST = "download.geofabrik.de"
lines = []
for family, kind, protocol, _, address in socket.getaddrinfo(HOST, 443, type=socket.SOCK_STREAM):
    start = time.time()
    try:
        with socket.socket(family, kind, protocol) as plain:
            plain.settimeout(15)
            plain.connect(address)
            step = "connected"
            with ssl.create_default_context().wrap_socket(plain, server_hostname=HOST) as secure:
                step = "TLS"
                secure.sendall(f"HEAD /robots.txt HTTP/1.1\r\nHost: {HOST}\r\nConnection: close\r\n\r\n".encode())
                result = secure.recv(200).split(b"\r\n")[0].decode("ascii", "replace")
    except OSError as error:
        result = f"{type(error).__name__}: {error}"
    lines.append(f"{address[0]}: {result}, {time.time() - start:.2f} s")
print("::notice title=Addresses::" + "%0A".join(lines))
