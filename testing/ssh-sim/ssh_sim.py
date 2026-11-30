"""Deterministic SSH CLI simulator emulating a MikroTik RB5009 RouterOS v7 router."""
import asyncio
import asyncssh

RESPONSES = {
    "/system/identity/print": """\
  name: RB5009-Edge
""",
    "/system/resource/print": """\
                   uptime: 2w3d4h15m10s
                  version: 7.16.2 (stable)
              free-memory: 768.0MiB
             total-memory: 1024.0MiB
                 cpu-load: 11%
               board-name: RB5009UG+S+
              temperature: 39C
""",
    "/interface/bridge/vlan/print terse": """\
0 bridge=bridge1 vlan-ids=10 tagged=sfp-sfpplus1,ether1 untagged=ether2 comment=MGMT
1 bridge=bridge1 vlan-ids=20 tagged=sfp-sfpplus1 untagged=ether3,ether4 comment=LAN
2 bridge=bridge1 vlan-ids=30 tagged=sfp-sfpplus1 untagged=ether5 comment=IOT
""",
    "/interface/bridge/port/print terse": """\
0 bridge=bridge1 interface=ether2 pvid=10
1 bridge=bridge1 interface=ether3 pvid=20
2 bridge=bridge1 interface=ether4 pvid=20
3 bridge=bridge1 interface=ether5 pvid=30
""",
    "/export terse": """\
# 2026-11-29 RouterOS 7.16.2
# model = RB5009UG+S+
/system identity set name=RB5009-Edge
/interface bridge add name=bridge1 vlan-filtering=yes
/interface bridge vlan add bridge=bridge1 tagged=sfp-sfpplus1,ether1 untagged=ether2 vlan-ids=10 comment=MGMT
/interface bridge vlan add bridge=bridge1 tagged=sfp-sfpplus1 untagged=ether3,ether4 vlan-ids=20 comment=LAN
/ip address add address=10.10.0.1/24 interface=bridge1
""",
}


class MikroTikSimServer(asyncssh.SSHServer):
    def begin_auth(self, username: str) -> bool:
        return True

    def password_auth_supported(self) -> bool:
        return True

    def validate_password(self, username: str, password: str) -> bool:
        return username == "admin" and password == "netwerk-sim-password"


async def handle_client(process: asyncssh.SSHServerProcess) -> None:
    cmd = (process.command or "").strip()
    if cmd in RESPONSES:
        process.stdout.write(RESPONSES[cmd])
    elif cmd.startswith("/ping"):
        process.stdout.write(
            "SEQ HOST SIZE TTL TIME STATUS\n"
            "  0 10.10.0.1 56 64 1ms120us\n"
            "  1 10.10.0.1 56 64 1ms240us\n"
            "  2 10.10.0.1 56 64 1ms180us\n"
            "    sent=3 received=3 packet-loss=0% min-rtt=1ms120us avg-rtt=1.18ms max-rtt=1ms240us\n"
        )
    else:
        process.stdout.write(f"unknown command: {cmd}\n")
    process.exit(0)


async def main() -> None:
    host_key = asyncssh.generate_private_key("ssh-ed25519")
    await asyncssh.create_server(
        MikroTikSimServer,
        "0.0.0.0",
        2222,
        server_host_keys=[host_key],
        process_factory=handle_client,
    )
    print("Netwerk MikroTik SSH simulator listening on 0.0.0.0:2222", flush=True)
    await asyncio.Event().wait()


if __name__ == "__main__":
    asyncio.run(main())
