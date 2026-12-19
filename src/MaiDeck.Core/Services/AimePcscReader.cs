using System.Runtime.InteropServices;
using System.Text;

namespace MaiDeck.Services;

/// <summary>One physical card read from a PC/SC reader.</summary>
public sealed class AimePhysicalCard
{
    /// <summary>20 hex chars (classic Aime / Mifare Classic 1K) or 16 hex chars (FeliCa IDm), uppercase.</summary>
    public string CardId { get; set; } = "";
    /// <summary>"Mifare Classic 1K" or "FeliCa".</summary>
    public string CardKind { get; set; } = "";
    public string ReaderName { get; set; } = "";
    public string AtrHex { get; set; } = "";
}

public sealed class AimePcscReadResult
{
    public AimePhysicalCard? Card { get; set; }
    public List<string> Readers { get; set; } = new();
    public string? Error { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>
/// Reads an entity Aime card through a PC/SC smart-card reader (ACR122U, PaSoRi RC-S300, ...).
/// Protocol mirrors Nat-Lab/aimeio-pcsc: classic Aime (Mifare Classic 1K) = read block 2 with the
/// Aime key and take bytes 6..15 (10 bytes → 20 hex chars); FeliCa = GET UID (8-byte IDm → 16 hex chars).
/// No reader is required to use the rest of MaiDeck; failures return a friendly message.
/// </summary>
public static class AimePcscReader
{
    private const uint SCardScopeUser = 0;
    private const uint SCardShareShared = 2;
    private const uint SCardProtocolT0 = 1;
    private const uint SCardProtocolT1 = 2;
    private const uint SCardLeaveCard = 0;
    private const uint SCardAttrAtrString = 0x00090303;

    private const int SCardENoSmartcard = unchecked((int)0x8010000C);
    private const int SCardESharingViolation = unchecked((int)0x8010000B);
    private const int SCardEReaderUnavailable = unchecked((int)0x80100017);
    private const int SCardENoService = unchecked((int)0x8010001D);
    private const int SCardENoReadersAvailable = unchecked((int)0x8010002E);
    private const int SCardWRemovedCard = unchecked((int)0x80100069);
    private const int SCardETimeout = unchecked((int)0x8010000A);

    [StructLayout(LayoutKind.Sequential)]
    private struct SCARD_IO_REQUEST
    {
        public uint dwProtocol;
        public uint cbPciLength;
    }

    [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
    private static extern int SCardEstablishContext(uint dwScope, IntPtr pvReserved1, IntPtr pvReserved2, out IntPtr phContext);

    [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
    private static extern int SCardReleaseContext(IntPtr hContext);

    [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
    private static extern int SCardListReaders(IntPtr hContext, string? mszGroups, StringBuilder? mszReaders, ref int pcchReaders);

    [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
    private static extern int SCardConnect(IntPtr hContext, string szReader, uint dwShareMode, uint dwPreferredProtocols, out IntPtr phCard, out uint pdwActiveProtocol);

    [DllImport("winscard.dll")]
    private static extern int SCardDisconnect(IntPtr hCard, uint dwDisposition);

    [DllImport("winscard.dll")]
    private static extern int SCardGetAttrib(IntPtr hCard, uint dwAttrId, byte[]? pbAttr, ref int pcbAttrLen);

    [DllImport("winscard.dll")]
    private static extern int SCardTransmit(IntPtr hCard, ref SCARD_IO_REQUEST pioSendPci, byte[] pbSendBuffer, int cbSendLength,
        IntPtr pioRecvPci, byte[] pbRecvBuffer, ref int pcbRecvLength);

    // ------------------------------------------------------------------ card-number helpers (pure, testable)

    /// <summary>Mifare Classic 1K Aime: 16-byte block 2 → bytes 6..15 → 20 hex chars.</summary>
    public static string? DecodeMifareBlock(byte[]? block)
    {
        if (block is not { Length: >= 16 }) return null;
        return Convert.ToHexString(block, 6, 10);
    }

    /// <summary>FeliCa: 8-byte IDm → 16 hex chars.</summary>
    public static string? DecodeFelicaUid(byte[]? uid)
    {
        if (uid is not { Length: 8 }) return null;
        return Convert.ToHexString(uid);
    }

    /// <summary>Guess card family from the ATR tail (aimeio-pcsc's ATR layout); null when unknown.</summary>
    public static string? AtrHint(byte[]? atr)
    {
        if (atr is not { Length: >= 15 }) return null;
        if (atr[12] == 0x03 && atr[13] == 0x00 && atr[14] == 0x01) return "Mifare";
        if (atr[12] == 0x11 && atr[13] == 0x00 && atr[14] == 0x3B) return "FeliCa";
        return null;
    }

    // ------------------------------------------------------------------ reader

    public static AimePcscReadResult Read(TimeSpan timeout, CancellationToken ct = default)
    {
        var result = new AimePcscReadResult();
        var ctx = IntPtr.Zero;
        var rc = SCardEstablishContext(SCardScopeUser, IntPtr.Zero, IntPtr.Zero, out ctx);
        if (rc != 0)
        {
            result.Error = rc == SCardENoService
                ? "Windows 智能卡服务（SCardSvr）未运行。请连接读卡器后重试；若仍失败可在「服务」中启动 SCardSvr。"
                : $"无法连接 Windows 智能卡服务（SCardEstablishContext 错误 0x{rc:X8}）。";
            return result;
        }
        try
        {
            var listRc = ListReaders(ctx, out var readers, out var listErr);
            if (!listRc)
            {
                result.Error = listErr;
                return result;
            }
            result.Readers = readers;
            if (readers.Count == 0)
            {
                result.Error = "未检测到 PC/SC 智能卡读卡器。请连接 ACR122U / PaSoRi RC-S300 等 USB NFC 读卡器（确认驱动已安装）后重试；也可以读取 DEVICE\\aime.txt / felica.txt，或在上面输入游戏「查看卡号」里的卡号。";
                return result;
            }

            var deadline = DateTime.UtcNow + timeout;
            var lastErr = "";
            while (DateTime.UtcNow < deadline)
            {
                if (ct.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    result.Error = "已取消读卡。";
                    return result;
                }
                foreach (var reader in readers)
                {
                    var crc = SCardConnect(ctx, reader, SCardShareShared, SCardProtocolT0 | SCardProtocolT1, out var card, out var proto);
                    if (crc != 0)
                    {
                        lastErr = Describe(crc);
                        continue;
                    }
                    try
                    {
                        var physical = TryReadCard(card, proto, reader, out var err);
                        if (physical is not null)
                        {
                            result.Card = physical;
                            return result;
                        }
                        lastErr = err ?? lastErr;
                    }
                    finally
                    {
                        SCardDisconnect(card, SCardLeaveCard);
                    }
                }
                Thread.Sleep(280);
            }

            result.Error = $"在 {Math.Max(1, (int)Math.Round(timeout.TotalSeconds))} 秒内没有读到实体 Aime 卡。"
                           + (lastErr.Length > 0 ? $"（读卡器返回：{lastErr}）" : "")
                           + " 请把 Aime 卡平放在读卡器上后重试。";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = "PC/SC 读卡器读取失败：" + ex.Message;
            return result;
        }
        finally
        {
            try { SCardReleaseContext(ctx); } catch { /* ignore */ }
        }
    }

    private static bool ListReaders(IntPtr ctx, out List<string> readers, out string error)
    {
        readers = new List<string>();
        error = "";
        var len = 0;
        var rc = SCardListReaders(ctx, null, null, ref len);
        if (rc == SCardENoReadersAvailable || (rc == 0 && len <= 1))
            return true;
        if (rc != 0)
        {
            error = $"枚举 PC/SC 读卡器失败（错误 0x{rc:X8}）。";
            return false;
        }
        var sb = new StringBuilder(len);
        rc = SCardListReaders(ctx, null, sb, ref len);
        if (rc != 0)
        {
            error = $"枚举 PC/SC 读卡器失败（错误 0x{rc:X8}）。";
            return false;
        }
        readers = sb.ToString().Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        return true;
    }

    private static string Describe(int rc) => rc switch
    {
        SCardENoSmartcard => "读卡器上没有卡",
        SCardESharingViolation => "读卡器被其他程序占用（例如游戏正在使用），请先退出游戏或关闭读卡程序",
        SCardEReaderUnavailable => "读卡器不可用",
        SCardWRemovedCard => "卡已移开",
        SCardETimeout => "读卡超时",
        _ => $"错误 0x{rc:X8}",
    };

    private static AimePhysicalCard? TryReadCard(IntPtr hCard, uint proto, string reader, out string? error)
    {
        error = null;
        var atr = GetAtr(hCard);
        var hint = AtrHint(atr);
        var order = hint == "Mifare" ? new[] { "Mifare", "FeliCa" } : new[] { "FeliCa", "Mifare" };

        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var kind in order)
            {
                var id = kind == "FeliCa" ? TryFelica(hCard, proto) : TryMifare(hCard, proto);
                if (!string.IsNullOrEmpty(id))
                {
                    return new AimePhysicalCard
                    {
                        CardId = id!,
                        CardKind = kind == "Mifare" ? "Mifare Classic 1K" : "FeliCa",
                        ReaderName = reader,
                        AtrHex = Convert.ToHexString(atr),
                    };
                }
            }
            if (pass == 0)
            {
                // Some readers (ACR122U in auto mode) need an explicit PN532 InListPassiveTarget first.
                SendApdu(hCard, proto, new byte[] { 0xFF, 0x00, 0x00, 0x00, 0x04, 0xD4, 0x4A, 0x01, 0x00 });
            }
        }

        error = $"未能从卡中解析出 Aime 卡号（ATR {Convert.ToHexString(atr)}）";
        return null;
    }

    private static byte[] GetAtr(IntPtr hCard)
    {
        try
        {
            var len = 64;
            var buf = new byte[len];
            var rc = SCardGetAttrib(hCard, SCardAttrAtrString, buf, ref len);
            if (rc != 0 || len <= 0 || len > buf.Length) return Array.Empty<byte>();
            var atr = new byte[len];
            Array.Copy(buf, atr, len);
            return atr;
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    private static string? TryFelica(IntPtr hCard, uint proto)
    {
        var data = SendApdu(hCard, proto, new byte[] { 0xFF, 0xCA, 0x00, 0x00, 0x00 });
        return DecodeFelicaUid(data);
    }

    private static string? TryMifare(IntPtr hCard, uint proto)
    {
        // load Aime key "WCCFv2" into the reader, auth block 2, read block 2 (same sequence as aimeio-pcsc)
        if (SendApdu(hCard, proto, new byte[] { 0xFF, 0x82, 0x00, 0x00, 0x06, 0x57, 0x43, 0x43, 0x46, 0x76, 0x32 }) is null) return null;
        if (SendApdu(hCard, proto, new byte[] { 0xFF, 0x86, 0x00, 0x00, 0x05, 0x01, 0x00, 0x02, 0x61, 0x00 }) is null) return null;
        var block = SendApdu(hCard, proto, new byte[] { 0xFF, 0xB0, 0x00, 0x02, 0x10 });
        return DecodeMifareBlock(block);
    }

    /// <summary>Send a short APDU; returns response data without SW1/SW2 when SW == 0x9000, else null.</summary>
    private static byte[]? SendApdu(IntPtr hCard, uint proto, byte[] cmd)
    {
        try
        {
            var io = new SCARD_IO_REQUEST { dwProtocol = proto, cbPciLength = 8 };
            var buf = new byte[512];
            var len = buf.Length;
            var rc = SCardTransmit(hCard, ref io, cmd, cmd.Length, IntPtr.Zero, buf, ref len);
            if (rc != 0 || len < 2) return null;
            if (buf[len - 2] != 0x90 || buf[len - 1] != 0x00) return null;
            var data = new byte[len - 2];
            Array.Copy(buf, data, data.Length);
            return data;
        }
        catch
        {
            return null;
        }
    }
}
