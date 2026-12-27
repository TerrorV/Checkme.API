#!/usr/bin/env python3
"""The way of the smoke test's browsers to a gateway on this machine (scripts/stack.sh smoke, CM-096).

    smoke-clients.py PORT GATEWAY_PORT

Checkme.API allows each client address a number of calls a minute (CHECKME_RATE_LIMIT). The tests stand for many
people, but their browsers all run here and would be one client, 127.0.0.1, which uses that up. This listens on
127.0.0.1:PORT and passes every connection on, unread, to 127.0.0.1:GATEWAY_PORT, each from another address of this
machine (127.0.0.0/8, Linux). The limit itself stays as it is, for the tests' addresses and for everybody else.
"""

import asyncio
import ipaddress
import itertools
import random
import sys

FIRST = int(ipaddress.IPv4Address("127.1.0.0"))
COUNT = int(ipaddress.IPv4Address("127.255.0.0")) - FIRST

# From a random one on, so that a run right after another does not get the addresses that one has used.
numbers = itertools.count(random.randrange(COUNT))


def next_address():
    return str(ipaddress.IPv4Address(FIRST + next(numbers) % COUNT))


async def pump(reader, writer):
    while data := await reader.read(65536):
        writer.write(data)
        await writer.drain()
    # This side has said all it had to; the other may still be answering.
    writer.write_eof()


async def serve(reader, writer, gateway_port):
    writers = [writer]
    try:
        up_reader, up_writer = await asyncio.open_connection("127.0.0.1", gateway_port, local_addr=(next_address(), 0))
        writers.append(up_writer)
        async with asyncio.TaskGroup() as both:
            both.create_task(pump(reader, up_writer))
            both.create_task(pump(up_reader, writer))
    except* OSError:
        pass  # A browser that closes a page, or a gateway that stops, resets its connections: the other end is closed too.
    finally:
        for each in writers:
            each.close()


async def main(port, gateway_port):
    server = await asyncio.start_server(lambda r, w: serve(r, w, gateway_port), "127.0.0.1", port)
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    asyncio.run(main(int(sys.argv[1]), int(sys.argv[2])))
