using System.Net;
using System.Text;
using AmbilightEngine.Core.Hardware;

namespace AmbilightEngine.Core.Tests;

public sealed class WledMdnsDiscoveryTests
{
    [Fact]
    public void BuildQuery_ProducesValidMdnsPtrPacket()
    {
        byte[] packet = MdnsPacketCodec.BuildQuery(MdnsPacketCodec.WledServiceName, MdnsRecordType.PTR, requestUnicastResponse: true);

        Assert.True(packet.Length > 12);
        // QDCOUNT = 1
        Assert.Equal(0, packet[4]);
        Assert.Equal(1, packet[5]);
        // Końcowe 4 bajty: QTYPE = 12 (PTR), QCLASS = 0x8001 (IN + QU)
        Assert.Equal(0x00, packet[^4]);
        Assert.Equal(0x0C, packet[^3]);
        Assert.Equal(0x80, packet[^2]);
        Assert.Equal(0x01, packet[^1]);
    }

    [Fact]
    public void BuildQuery_ThrowsOnEmptyServiceName()
    {
        Assert.Throws<ArgumentException>(() => MdnsPacketCodec.BuildQuery("   "));
    }

    [Fact]
    public void ParseResponse_DecodesCompressedPtrSrvTxtARecords()
    {
        // Ręcznie skonstruowany pakiet odpowiedzi mDNS z kompresją nazw 0xC0:
        // Answer 1: PTR _wled._tcp.local -> wled-salon._wled._tcp.local
        // Additional 1: SRV wled-salon._wled._tcp.local -> port 80, target wled-salon.local
        // Additional 2: TXT wled-salon._wled._tcp.local -> mac=AABBCCDDEEFF
        // Additional 3: A   wled-salon.local -> 192.168.1.42
        var pkt = new List<byte>();

        // Header: ID=0, Flags=0x8400 (Response + Authoritative), QD=0, AN=1, NS=0, AR=3
        pkt.AddRange(new byte[] { 0x00, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x03 });

        int serviceNameOffset = pkt.Count; // 12: _wled._tcp.local
        WriteLabels(pkt, "_wled", "_tcp", "local");

        // PTR record
        WriteUInt16(pkt, (ushort)MdnsRecordType.PTR);
        WriteUInt16(pkt, 1); // IN
        WriteUInt32(pkt, 120);
        int ptrRdataLenPos = pkt.Count;
        WriteUInt16(pkt, 0); // placeholder
        int instanceNameOffset = pkt.Count;
        WriteSingleLabel(pkt, "wled-salon");
        WritePointer(pkt, serviceNameOffset); // kompresja -> ._wled._tcp.local
        PatchUInt16(pkt, ptrRdataLenPos, (ushort)(pkt.Count - (ptrRdataLenPos + 2)));

        // SRV record (nazwa = wskaźnik do instanceNameOffset)
        WritePointer(pkt, instanceNameOffset);
        WriteUInt16(pkt, (ushort)MdnsRecordType.SRV);
        WriteUInt16(pkt, 0x8001);
        WriteUInt32(pkt, 120);
        int srvRdataLenPos = pkt.Count;
        WriteUInt16(pkt, 0);
        WriteUInt16(pkt, 0); // priority
        WriteUInt16(pkt, 0); // weight
        WriteUInt16(pkt, 80); // port
        int hostNameOffset = pkt.Count;
        WriteLabels(pkt, "wled-salon", "local");
        PatchUInt16(pkt, srvRdataLenPos, (ushort)(pkt.Count - (srvRdataLenPos + 2)));

        // TXT record
        WritePointer(pkt, instanceNameOffset);
        WriteUInt16(pkt, (ushort)MdnsRecordType.TXT);
        WriteUInt16(pkt, 0x8001);
        WriteUInt32(pkt, 120);
        byte[] txtBytes = Encoding.UTF8.GetBytes("mac=AABBCCDDEEFF");
        WriteUInt16(pkt, (ushort)(txtBytes.Length + 1));
        pkt.Add((byte)txtBytes.Length);
        pkt.AddRange(txtBytes);

        // A record
        WritePointer(pkt, hostNameOffset);
        WriteUInt16(pkt, (ushort)MdnsRecordType.A);
        WriteUInt16(pkt, 0x8001);
        WriteUInt32(pkt, 120);
        WriteUInt16(pkt, 4);
        pkt.AddRange(new byte[] { 192, 168, 1, 42 });

        List<MdnsResourceRecord> records = MdnsPacketCodec.ParseResponse(pkt.ToArray());
        Assert.Equal(4, records.Count);

        var ptr = Assert.Single(records, r => r.Type == (ushort)MdnsRecordType.PTR);
        Assert.Equal("_wled._tcp.local", ptr.Name);
        Assert.Equal("wled-salon._wled._tcp.local", ptr.TargetName);

        var srv = Assert.Single(records, r => r.Type == (ushort)MdnsRecordType.SRV);
        Assert.Equal("wled-salon._wled._tcp.local", srv.Name);
        Assert.Equal("wled-salon.local", srv.TargetName);
        Assert.Equal(80, srv.Port);

        var txt = Assert.Single(records, r => r.Type == (ushort)MdnsRecordType.TXT);
        Assert.NotNull(txt.TxtEntries);
        Assert.Equal("AABBCCDDEEFF", txt.TxtEntries!["mac"]);

        var a = Assert.Single(records, r => r.Type == (ushort)MdnsRecordType.A);
        Assert.Equal("wled-salon.local", a.Name);
        Assert.Equal(IPAddress.Parse("192.168.1.42"), a.IPv4Address);
    }

    [Fact]
    public void ParseResponse_DoesNotCrashOrLoopOnMalformedOrCyclicPackets()
    {
        Assert.Empty(MdnsPacketCodec.ParseResponse(Array.Empty<byte>()));
        Assert.Empty(MdnsPacketCodec.ParseResponse(new byte[5]));

        // Zapętlony wskaźnik kompresji (offset 12 wskazuje sam na siebie: 0xC0 0x0C)
        byte[] cyclic =
        {
            0x00, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
            0xC0, 0x0C,
            0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 1, 2, 3, 4
        };
        Assert.Empty(MdnsPacketCodec.ParseResponse(cyclic));
    }

    [Theory]
    [InlineData("wled-biurko._wled._tcp.local", "wled-biurko")]
    [InlineData("wled-tv._wled._tcp.local.", "wled-tv")]
    [InlineData("prosta-nazwa", "prosta-nazwa")]
    public void ExtractInstanceName_ReturnsFriendlyName(string full, string expected)
    {
        Assert.Equal(expected, MdnsPacketCodec.ExtractInstanceName(full));
    }

    [Fact]
    public void ParseResponse_TxtWithEmptyEntryContinuesParsingRemainingEntries()
    {
        var pkt = new List<byte>();
        // Header: Response, QD=0, AN=1, NS=0, AR=0
        pkt.AddRange(new byte[] { 0x00, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00 });
        WriteLabels(pkt, "wled-desk", "_wled", "_tcp", "local");
        WriteUInt16(pkt, (ushort)MdnsRecordType.TXT);
        WriteUInt16(pkt, 1);
        WriteUInt32(pkt, 120);

        byte[] entry = Encoding.UTF8.GetBytes("mac=112233445566");
        WriteUInt16(pkt, (ushort)(1 + 1 + entry.Length));
        pkt.Add(0x00); // pusty wpis TXT (RFC 6763)
        pkt.Add((byte)entry.Length);
        pkt.AddRange(entry);

        List<MdnsResourceRecord> records = MdnsPacketCodec.ParseResponse(pkt.ToArray());
        var txt = Assert.Single(records);
        Assert.NotNull(txt.TxtEntries);
        Assert.Equal("112233445566", txt.TxtEntries!["mac"]);
    }

    private static void WriteLabels(List<byte> buf, params string[] labels)
    {
        foreach (string label in labels)
        {
            WriteSingleLabel(buf, label);
        }
        buf.Add(0x00);
    }

    private static void WriteSingleLabel(List<byte> buf, string label)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(label);
        buf.Add((byte)bytes.Length);
        buf.AddRange(bytes);
    }

    private static void WritePointer(List<byte> buf, int offset)
    {
        buf.Add((byte)(0xC0 | ((offset >> 8) & 0x3F)));
        buf.Add((byte)(offset & 0xFF));
    }

    private static void WriteUInt16(List<byte> buf, ushort val)
    {
        buf.Add((byte)(val >> 8));
        buf.Add((byte)(val & 0xFF));
    }

    private static void PatchUInt16(List<byte> buf, int index, ushort val)
    {
        buf[index] = (byte)(val >> 8);
        buf[index + 1] = (byte)(val & 0xFF);
    }

    private static void WriteUInt32(List<byte> buf, uint val)
    {
        buf.Add((byte)((val >> 24) & 0xFF));
        buf.Add((byte)((val >> 16) & 0xFF));
        buf.Add((byte)((val >> 8) & 0xFF));
        buf.Add((byte)(val & 0xFF));
    }
}
