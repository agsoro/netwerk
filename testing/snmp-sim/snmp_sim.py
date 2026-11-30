"""Deterministic SNMP v2c simulator emulating a MikroTik CRS326 switch."""
import asyncio
from pysnmp.carrier.asyncio.dgram import udp
from pysnmp.entity import engine, config
from pysnmp.entity.rfc3413 import cmdrsp, context
from pysnmp.smi import builder
from pysnmp.proto.rfc1902 import OctetString, Integer, Counter32, Gauge32, TimeTicks

OIDS = {
    (1, 3, 6, 1, 2, 1, 1, 1, 0): OctetString("RouterOS CRS326-24G-2S+ (Netwerk SNMP Sim)"),
    (1, 3, 6, 1, 2, 1, 1, 3, 0): TimeTicks(8640000),
    (1, 3, 6, 1, 2, 1, 1, 5, 0): OctetString("CRS326-Core"),
    # IF-MIB interfaces
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 2, 1): OctetString("sfp-sfpplus1"),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 2, 2): OctetString("ether1"),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 2, 3): OctetString("ether2"),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 5, 1): Gauge32(1000000000),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 5, 2): Gauge32(1000000000),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 5, 3): Gauge32(1000000000),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 7, 1): Integer(1),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 7, 2): Integer(1),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 7, 3): Integer(1),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 8, 1): Integer(1),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 8, 2): Integer(1),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 8, 3): Integer(2),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 10, 1): Counter32(125000000),
    (1, 3, 6, 1, 2, 1, 2, 2, 1, 16, 1): Counter32(98000000),
    # Q-BRIDGE-MIB VLANs & PVIDs
    (1, 3, 6, 1, 2, 1, 17, 7, 1, 4, 3, 1, 1, 10): OctetString("MGMT"),
    (1, 3, 6, 1, 2, 1, 17, 7, 1, 4, 3, 1, 1, 20): OctetString("LAN"),
    (1, 3, 6, 1, 2, 1, 17, 7, 1, 4, 5, 1, 1, 2): Gauge32(10),
    (1, 3, 6, 1, 2, 1, 17, 7, 1, 4, 5, 1, 1, 3): Gauge32(20),
    # LLDP-MIB neighbor -> RB5009-Edge
    (1, 0, 8802, 1, 1, 2, 1, 4, 1, 1, 9, 0, 1, 1): OctetString("RB5009-Edge"),
    (1, 0, 8802, 1, 1, 2, 1, 4, 1, 1, 7, 0, 1, 1): OctetString("sfp-sfpplus1"),
}


async def main() -> None:
    snmp_engine = engine.SnmpEngine()
    config.add_transport(
        snmp_engine,
        udp.DOMAIN_NAME,
        udp.UdpTransport().open_server_mode(("0.0.0.0", 1161)),
    )
    config.add_v1_system(snmp_engine, "my-area", "public")
    config.add_vacm_user(snmp_engine, 2, "my-area", "noAuthNoPriv", (1,), (1,))

    snmp_context = context.SnmpContext(snmp_engine)
    mib_instrum = snmp_context.get_mib_instrum()
    mib_builder = mib_instrum.get_mib_builder()
    MibScalar, MibScalarInstance = mib_builder.import_symbols(
        "SNMPv2-SMI", "MibScalar", "MibScalarInstance"
    )

    exports = {}
    registered_scalars = set()
    for idx, (oid, val) in enumerate(sorted(OIDS.items())):
        parent = oid[:-1]
        if parent not in registered_scalars:
            exports[f"simScalar{idx}"] = MibScalar(parent, val.clone()).setMaxAccess("readonly")
            registered_scalars.add(parent)
        exports[f"simNode{idx}"] = MibScalarInstance(parent, (oid[-1],), val)
    mib_builder.export_symbols("__NETWERK_SIM__", **exports)

    cmdrsp.GetCommandResponder(snmp_engine, snmp_context)
    cmdrsp.NextCommandResponder(snmp_engine, snmp_context)
    cmdrsp.BulkCommandResponder(snmp_engine, snmp_context)

    print("Netwerk SNMP simulator listening on 0.0.0.0:1161/udp", flush=True)
    await asyncio.Event().wait()


if __name__ == "__main__":
    asyncio.run(main())
