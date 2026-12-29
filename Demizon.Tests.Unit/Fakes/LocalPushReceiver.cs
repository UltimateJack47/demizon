using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Demizon.Dal.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Demizon.Tests.Unit.Fakes;

/// <summary>
/// Místní náhrada push služby prohlížeče: přijme web push ze skutečné knihovny a rozšifruje ho
/// (kódování <c>aesgcm</c>), takže jde ověřit, co by prohlížeč opravdu dostal.
/// </summary>
internal sealed class LocalPushReceiver : IAsyncDisposable
{
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _auth = RandomNumberGenerator.GetBytes(16);
    private readonly List<JsonElement> _payloads = [];
    private readonly WebApplication _app;

    private LocalPushReceiver(WebApplication app) => _app = app;

    public IReadOnlyList<JsonElement> Payloads { get { lock (_payloads) return _payloads.ToList(); } }

    public static async Task<LocalPushReceiver> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var receiver = new LocalPushReceiver(builder.Build());
        receiver._app.MapPost("/push/{id}", receiver.ReceiveAsync);
        await receiver._app.StartAsync();
        return receiver;
    }

    public PushSubscription NewSubscription(string id) => new()
    {
        Endpoint = $"{Address}/push/{id}",
        P256dh = Base64Url.EncodeToString(PublicKey(_key)),
        Auth = Base64Url.EncodeToString(_auth),
    };

    private string Address => _app.Urls.Single();

    private async Task<IResult> ReceiveAsync(HttpRequest request)
    {
        using var body = new MemoryStream();
        await request.Body.CopyToAsync(body);
        var payload = JsonDocument.Parse(Decrypt(
            body.ToArray(), HeaderKey(request, "Encryption", "salt="), HeaderKey(request, "Crypto-Key", "dh="))).RootElement;
        lock (_payloads) _payloads.Add(payload);
        return Results.StatusCode(StatusCodes.Status201Created);
    }

    private static byte[] HeaderKey(HttpRequest request, string header, string name) =>
        Base64Url.DecodeFromChars(request.Headers[header].ToString()
            .Split(';', ',').Select(p => p.Trim()).Single(p => p.StartsWith(name, StringComparison.Ordinal))[name.Length..]
            .TrimEnd('='));

    private byte[] Decrypt(byte[] body, byte[] salt, byte[] senderKey)
    {
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderKey[1..33], Y = senderKey[33..65] },
        });
        var shared = _key.DeriveRawSecretAgreement(sender.PublicKey);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, _auth, Encoding.ASCII.GetBytes("Content-Encoding: auth\0"));

        byte[] context = [.. "P-256\0"u8, 0, 65, .. PublicKey(_key), 0, 65, .. senderKey];
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, [.. "Content-Encoding: aesgcm\0"u8, .. context]);
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, [.. "Content-Encoding: nonce\0"u8, .. context]);

        const int tagSize = 16;
        var plain = new byte[body.Length - tagSize];
        using var aes = new AesGcm(key, tagSize);
        aes.Decrypt(nonce, body.AsSpan(..^tagSize), body.AsSpan(^tagSize..), plain);

        var padding = (plain[0] << 8) + plain[1];
        return plain[(2 + padding)..];
    }

    private static byte[] PublicKey(ECDiffieHellman key)
    {
        var q = key.ExportParameters(includePrivateParameters: false).Q;
        return [4, .. q.X!, .. q.Y!];
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _key.Dispose();
    }
}
