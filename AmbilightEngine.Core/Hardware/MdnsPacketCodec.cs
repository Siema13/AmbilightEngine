using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace AmbilightEngine.Core.Hardware
{
    public enum MdnsRecordType : ushort
    {
        A = 1,
        PTR = 12,
        TXT = 16,
        SRV = 33
    }

    public sealed class MdnsResourceRecord
    {
        public string Name { get; init; } = string.Empty;
        public ushort Type { get; init; }
        public uint Ttl { get; init; }
        public string? TargetName { get; init; }
        public int Port { get; init; }
        public IPAddress? IPv4Address { get; init; }
        public Dictionary<string, string>? TxtEntries { get; init; }
    }

    /// <summary>
    /// Kodek pakietów DNS-SD / mDNS (RFC 1035 / RFC 6762 / RFC 6763) do zapytań PTR/A
    /// i dekodowania odpowiedzi z bezpieczną obsługą kompresji nazw (0xC0).
    /// </summary>
    public static class MdnsPacketCodec
    {
        public const string WledServiceName = "_wled._tcp.local";

        /// <summary>
        /// Buduje pakiet zapytania mDNS (domyślnie z ustawionym bitem QU = 0x8001, aby urządzenia
        /// odsyłały odpowiedź unicast bezpośrednio na lokalny port UDP klienta).
        /// </summary>
        public static byte[] BuildQuery(string serviceName, MdnsRecordType recordType = MdnsRecordType.PTR, bool requestUnicastResponse = true)
        {
            if (string.IsNullOrWhiteSpace(serviceName))
            {
                throw new ArgumentException("Nazwa usługi mDNS nie może być pusta.", nameof(serviceName));
            }

            var buffer = new List<byte>(64);

            // Nagłówek DNS (12 bajtów): ID=0, Flags=0, QDCOUNT=1, AN/NS/AR=0
            buffer.Add(0x00); buffer.Add(0x00); // Transaction ID (0 w mDNS)
            buffer.Add(0x00); buffer.Add(0x00); // Standard query
            buffer.Add(0x00); buffer.Add(0x01); // QDCOUNT = 1
            buffer.Add(0x00); buffer.Add(0x00); // ANCOUNT = 0
            buffer.Add(0x00); buffer.Add(0x00); // NSCOUNT = 0
            buffer.Add(0x00); buffer.Add(0x00); // ARCOUNT = 0

            WriteDomainName(buffer, serviceName);

            ushort qType = (ushort)recordType;
            buffer.Add((byte)(qType >> 8));
            buffer.Add((byte)(qType & 0xFF));

            // QCLASS: IN (0x0001) + opcjonalny bit QU (0x8000)
            ushort qClass = requestUnicastResponse ? (ushort)0x8001 : (ushort)0x0001;
            buffer.Add((byte)(qClass >> 8));
            buffer.Add((byte)(qClass & 0xFF));

            return buffer.ToArray();
        }

        /// <summary>
        /// Parsuje odpowiedź mDNS i zwraca wszystkie poprawne rekordy z sekcji Answer, Authority i Additional.
        /// Odporny na ucięte pakiety i zapętlone wskaźniki kompresji.
        /// </summary>
        public static List<MdnsResourceRecord> ParseResponse(ReadOnlySpan<byte> packet)
        {
            var records = new List<MdnsResourceRecord>();
            if (packet.Length < 12)
            {
                return records;
            }

            ushort flags = ReadUInt16(packet, 2);
            bool isResponse = (flags & 0x8000) != 0;
            if (!isResponse)
            {
                return records;
            }

            ushort qdCount = ReadUInt16(packet, 4);
            ushort anCount = ReadUInt16(packet, 6);
            ushort nsCount = ReadUInt16(packet, 8);
            ushort arCount = ReadUInt16(packet, 10);

            int offset = 12;

            // Pomiń sekcję pytań
            for (int i = 0; i < qdCount; i++)
            {
                if (!TryReadDomainName(packet, ref offset, out _))
                {
                    return records;
                }

                if (offset + 4 > packet.Length)
                {
                    return records;
                }

                offset += 4; // QTYPE + QCLASS
            }

            int totalRecords = anCount + nsCount + arCount;
            for (int i = 0; i < totalRecords; i++)
            {
                if (!TryReadDomainName(packet, ref offset, out string name))
                {
                    break;
                }

                if (offset + 10 > packet.Length)
                {
                    break;
                }

                ushort type = ReadUInt16(packet, offset);
                // ushort rrClass = ReadUInt16(packet, offset + 2);
                uint ttl = ReadUInt32(packet, offset + 4);
                ushort rdLength = ReadUInt16(packet, offset + 8);
                offset += 10;

                if (offset + rdLength > packet.Length)
                {
                    break;
                }

                int rdataStart = offset;
                int rdataEnd = offset + rdLength;

                switch ((MdnsRecordType)type)
                {
                    case MdnsRecordType.PTR:
                    {
                        int ptrOffset = rdataStart;
                        if (TryReadDomainName(packet, ref ptrOffset, out string target))
                        {
                            records.Add(new MdnsResourceRecord
                            {
                                Name = name,
                                Type = type,
                                Ttl = ttl,
                                TargetName = target
                            });
                        }
                        break;
                    }

                    case MdnsRecordType.SRV:
                    {
                        if (rdLength >= 6)
                        {
                            int port = ReadUInt16(packet, rdataStart + 4);
                            int targetOffset = rdataStart + 6;
                            if (TryReadDomainName(packet, ref targetOffset, out string target))
                            {
                                records.Add(new MdnsResourceRecord
                                {
                                    Name = name,
                                    Type = type,
                                    Ttl = ttl,
                                    Port = port,
                                    TargetName = target
                                });
                            }
                        }
                        break;
                    }

                    case MdnsRecordType.A:
                    {
                        if (rdLength == 4)
                        {
                            var ip = new IPAddress(packet.Slice(rdataStart, 4));
                            records.Add(new MdnsResourceRecord
                            {
                                Name = name,
                                Type = type,
                                Ttl = ttl,
                                IPv4Address = ip
                            });
                        }
                        break;
                    }

                    case MdnsRecordType.TXT:
                    {
                        var txt = ParseTxtRecords(packet.Slice(rdataStart, rdLength));
                        records.Add(new MdnsResourceRecord
                        {
                            Name = name,
                            Type = type,
                            Ttl = ttl,
                            TxtEntries = txt
                        });
                        break;
                    }
                }

                offset = rdataEnd;
            }

            return records;
        }

        /// <summary>
        /// Wyodrębnia przyjazną nazwę instancji z pełnej nazwy usługi DNS-SD,
        /// np. "wled-biurko._wled._tcp.local" -> "wled-biurko".
        /// </summary>
        public static string ExtractInstanceName(string fullServiceInstanceName)
        {
            if (string.IsNullOrWhiteSpace(fullServiceInstanceName))
            {
                return string.Empty;
            }

            const string suffix = "._wled._tcp.local";
            string trimmed = fullServiceInstanceName.Trim().TrimEnd('.');
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^suffix.Length];
            }

            int dot = trimmed.IndexOf('.');
            return dot > 0 ? trimmed[..dot] : trimmed;
        }

        private static void WriteDomainName(List<byte> buffer, string domainName)
        {
            string[] labels = domainName.Trim().TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
            foreach (string label in labels)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(label);
                if (utf8.Length == 0 || utf8.Length > 63)
                {
                    throw new ArgumentException($"Nieprawidłowa etykieta DNS: '{label}'.", nameof(domainName));
                }

                buffer.Add((byte)utf8.Length);
                buffer.AddRange(utf8);
            }

            buffer.Add(0x00);
        }

        /// <summary>
        /// Dekoduje nazwę domenową DNS z obsługą wskaźników kompresji (0xC0) i limitem skoków.
        /// </summary>
        internal static bool TryReadDomainName(ReadOnlySpan<byte> packet, ref int offset, out string domainName)
        {
            domainName = string.Empty;
            if (offset < 0 || offset >= packet.Length)
            {
                return false;
            }

            var labels = new List<string>();
            int cursor = offset;
            int endOffset = -1;
            int jumps = 0;
            const int maxJumps = 16;

            while (cursor < packet.Length)
            {
                byte len = packet[cursor];

                if (len == 0)
                {
                    if (endOffset < 0)
                    {
                        endOffset = cursor + 1;
                    }

                    offset = endOffset;
                    domainName = string.Join('.', labels);
                    return true;
                }

                // Wskaźnik kompresji (najstarsze 2 bity == 11)
                if ((len & 0xC0) == 0xC0)
                {
                    if (cursor + 1 >= packet.Length)
                    {
                        return false;
                    }

                    int pointer = ((len & 0x3F) << 8) | packet[cursor + 1];
                    if (pointer >= packet.Length || ++jumps > maxJumps)
                    {
                        return false;
                    }

                    if (endOffset < 0)
                    {
                        endOffset = cursor + 2;
                    }

                    cursor = pointer;
                    continue;
                }

                // Zarezerwowane bity nieobsługiwane w standardowym DNS
                if ((len & 0xC0) != 0)
                {
                    return false;
                }

                cursor++;
                if (cursor + len > packet.Length)
                {
                    return false;
                }

                labels.Add(Encoding.UTF8.GetString(packet.Slice(cursor, len)));
                cursor += len;
            }

            return false;
        }

        private static Dictionary<string, string> ParseTxtRecords(ReadOnlySpan<byte> rdata)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int idx = 0;
            while (idx < rdata.Length)
            {
                byte len = rdata[idx++];
                if (len == 0)
                {
                    continue;
                }

                if (idx + len > rdata.Length)
                {
                    break;
                }

                string entry = Encoding.UTF8.GetString(rdata.Slice(idx, len));
                idx += len;

                int eq = entry.IndexOf('=');
                if (eq > 0)
                {
                    result[entry[..eq]] = entry[(eq + 1)..];
                }
                else if (!string.IsNullOrWhiteSpace(entry))
                {
                    result[entry] = string.Empty;
                }
            }

            return result;
        }

        private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset)
            => (ushort)((data[offset] << 8) | data[offset + 1]);

        private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset)
            => ((uint)data[offset] << 24)
               | ((uint)data[offset + 1] << 16)
               | ((uint)data[offset + 2] << 8)
               | data[offset + 3];
    }
}
