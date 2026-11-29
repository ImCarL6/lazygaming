using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StreemuPlay;

// Formato do canal de controle com o Streemu (spec 039, 4.2), lado do launcher. A fonte da verdade é o código do Streemu
// (app/Streemu/Ponte/Protocolo.cs): se uma regra mudar lá, muda aqui junto. O teste confere um vetor de MAC gerado por aquele código.
//
// Uma mensagem é uma linha JSON UTF-8 (até MaxLine bytes) com v, id, seq e mac (HMAC-SHA256 em base64). O conteúdo assinado são as linhas
// "streemu-ponte/1", "dir=c2s" (launcher para o Streemu) ou "dir=s2c", "desafio=<o da conexão>" e um "chave=valor" por campo de topo (menos mac)
// em ordem ordinal de chave. Texto como está; inteiro em decimal; true/false; nulo vazio; lista de escalares como [a,b]. '\' vira "\\" e '\n' vira "\n".
public static class StreemuWire
{
    public const int Version = 1, MaxLine = 4096, MaxName = 32;
    // Nome que o launcher informa ao Streemu no pedido de pareamento (campo "nome"; o Streemu não o tem fixo no código).
    public const string LauncherName = "Streemu Play";
    const string Header = "streemu-ponte/1";

    static readonly Regex FieldKey = new("^[a-z0-9_]{1,24}$", RegexOptions.Compiled);
    static readonly Regex RequestId = new("^[A-Za-z0-9_-]{8,64}$", RegexOptions.Compiled);
    static readonly Regex Code6 = new("^[0-9]{6}$", RegexOptions.Compiled);

    public static bool ValidRequest(string? id) => id != null && RequestId.IsMatch(id);
    public static bool ValidCode(string? code) => code != null && Code6.IsMatch(code);
    public static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxName && name == name.Trim() && !name.Any(c => char.IsControl(c) || (int)c is 0x2028 or 0x2029 or 0x202E);

    public static string NewRequest() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
    public static string NewMessageId() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('+', '-').Replace('/', '_');

    public static JsonObject? ReadLine(string? line) {
        if (string.IsNullOrEmpty(line) || Encoding.UTF8.GetByteCount(line) > MaxLine) return null;
        try { return JsonNode.Parse(line, null, new JsonDocumentOptions { MaxDepth = 8 }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    // Conteúdo que entra no HMAC. Nulo se a mensagem tem campo que o formato não aceita.
    public static string? Canonical(JsonObject msg, bool fromLauncher, string challenge) {
        var sb = new StringBuilder();
        sb.Append(Header).Append('\n').Append(fromLauncher ? "dir=c2s" : "dir=s2c").Append('\n').Append("desafio=").Append(Escape(challenge));
        foreach (var key in msg.Select(p => p.Key).Where(k => k != "mac").OrderBy(k => k, StringComparer.Ordinal)) {
            if (!FieldKey.IsMatch(key)) return null;
            var value = Value(msg[key]);
            if (value == null) return null;
            sb.Append('\n').Append(key).Append('=').Append(value);
        }
        return sb.ToString();
    }

    static string? Value(JsonNode? node) {
        if (node == null) return "";
        if (node is JsonArray list) {
            var items = new List<string>();
            foreach (var item in list) {
                if (item is JsonArray or JsonObject) return null;
                var text = Value(item);
                if (text == null) return null;
                items.Add(text);
            }
            return "[" + string.Join(",", items) + "]";
        }
        if (node is not JsonValue v) return null;
        switch (v.GetValueKind()) {
            case JsonValueKind.String: return Escape(v.GetValue<string>());
            case JsonValueKind.True: return "true";
            case JsonValueKind.False: return "false";
            case JsonValueKind.Null: return "";
            case JsonValueKind.Number:
                return long.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var n)
                    ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            default: return null;
        }
    }

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\n", "\\n");

    public static string Sign(byte[] key, string canonical) => Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical)));
}

public enum StreemuRole { Launcher, Streemu }

public enum StreemuVerdict { Ok, Invalid, UnknownVersion, BadMac, BadSeq, RepeatedId }

// Um lado de UMA conexão já pareada: monta mensagens assinadas e confere as que chegam (mac, seq crescente, id novo). O estado morre com a conexão
// e o desafio é de cada conexão. O launcher usa StreemuRole.Launcher; os testes usam StreemuRole.Streemu para o servidor falso.
public sealed class StreemuChannel
{
    const int RememberedIds = 256;
    readonly byte[] key;
    readonly StreemuRole me;
    readonly object gate = new();
    long sentSeq, receivedSeq;
    readonly HashSet<string> ids = [];
    readonly Queue<string> order = new();
    public string Challenge { get; }

    public StreemuChannel(byte[] key, string challenge, StreemuRole me = StreemuRole.Launcher) { this.key = (byte[])key.Clone(); Challenge = challenge; this.me = me; }

    // Acrescenta v, id (se faltar), seq e mac. Nulo se algum campo não puder ser assinado.
    public string? Build(JsonObject fields) {
        lock (gate) {
            var msg = (JsonObject)fields.DeepClone();
            msg["v"] = StreemuWire.Version;
            if (msg["id"] == null) msg["id"] = StreemuWire.NewMessageId();
            msg["seq"] = ++sentSeq;
            msg.Remove("mac");
            var canonical = StreemuWire.Canonical(msg, me == StreemuRole.Launcher, Challenge);
            if (canonical == null) return null;
            msg["mac"] = StreemuWire.Sign(key, canonical);
            return msg.ToJsonString();
        }
    }

    // Só o Ok muda o estado (seq e ids lembrados).
    public StreemuVerdict Verify(string? line, out JsonObject? msg) {
        msg = null;
        var o = StreemuWire.ReadLine(line);
        if (o == null) return StreemuVerdict.Invalid;
        if (!(o["v"] is JsonValue vv && vv.TryGetValue<long>(out var v))) return StreemuVerdict.Invalid;
        if (v != StreemuWire.Version) return StreemuVerdict.UnknownVersion;
        if (!(o["mac"] is JsonValue mv && mv.TryGetValue<string>(out var mac))) return StreemuVerdict.BadMac;
        var canonical = StreemuWire.Canonical(o, me == StreemuRole.Streemu, Challenge);
        if (canonical == null) return StreemuVerdict.Invalid;
        var expected = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
        byte[] received;
        try { received = Convert.FromBase64String(mac); } catch (FormatException) { return StreemuVerdict.BadMac; }
        if (!CryptographicOperations.FixedTimeEquals(expected, received)) return StreemuVerdict.BadMac;
        if (!(o["seq"] is JsonValue sv && sv.TryGetValue<long>(out var seq))) return StreemuVerdict.Invalid;
        if (!(o["id"] is JsonValue iv && iv.TryGetValue<string>(out var id)) || id.Length is < 8 or > 64) return StreemuVerdict.Invalid;
        lock (gate) {
            if (seq <= receivedSeq) return StreemuVerdict.BadSeq;
            if (ids.Contains(id)) return StreemuVerdict.RepeatedId;
            receivedSeq = seq; ids.Add(id); order.Enqueue(id);
            if (order.Count > RememberedIds) ids.Remove(order.Dequeue());
        }
        msg = o;
        return StreemuVerdict.Ok;
    }
}

// Lê linhas UTF-8 de um fluxo com limite de tamanho. Linha maior que o limite encerra a leitura (quem manda isso não é o Streemu).
public sealed class StreemuLineReader(Stream stream)
{
    readonly byte[] buffer = new byte[1024];
    readonly List<byte> line = [];
    int start, end;

    public async Task<string?> ReadAsync(CancellationToken ct) {
        while (true) {
            while (start < end) {
                var b = buffer[start++];
                if (b == (byte)'\n') { var text = Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r'); line.Clear(); return text; }
                line.Add(b);
                if (line.Count > StreemuWire.MaxLine) return null;
            }
            start = 0;
            end = await stream.ReadAsync(buffer, ct);
            if (end == 0) return null;
        }
    }
}
