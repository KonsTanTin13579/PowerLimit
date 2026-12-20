"""Serve the laptop's clock to an ESP32 on a trusted local network."""

import argparse
import ipaddress
import socket
import struct
import time


NTP_EPOCH = 2_208_988_800


def timestamp(unix_time_ns):
    seconds, nanoseconds = divmod(unix_time_ns, 1_000_000_000)
    fraction = (nanoseconds << 32) // 1_000_000_000
    return struct.pack("!II", (seconds + NTP_EPOCH) & 0xFFFFFFFF, fraction)


def serve(address):
    ip = ipaddress.IPv4Address(address)
    if ip.is_unspecified or not (ip.is_private or ip.is_loopback):
        raise ValueError("Choose the laptop's private IPv4 address.")

    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as server:
        server.bind((address, 123))
        print(f"Local SNTP server listening on {address}:123 (Ctrl+C to stop)", flush=True)
        while True:
            request, peer = server.recvfrom(512)
            received = time.time_ns()
            if len(request) < 48 or request[0] & 7 != 3:
                continue
            version = (request[0] >> 3) & 7
            if version not in (3, 4):
                continue

            response = bytearray(48)
            response[0] = (version << 3) | 4
            response[1] = 1
            response[2] = request[2]
            response[3] = 236  # -20: nominal clock precision
            response[12:16] = b"LOCL"
            response[16:24] = timestamp(received)
            response[24:32] = request[40:48]
            response[32:40] = timestamp(received)
            response[40:48] = timestamp(time.time_ns())
            server.sendto(response, peer)
            print(f"Time sent to {peer[0]}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("address", help="Laptop's LAN IPv4 address")
    args = parser.parse_args()
    try:
        serve(args.address)
    except KeyboardInterrupt:
        pass
