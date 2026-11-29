using System.Text.Json;
using Ylm.Agent.Core;
using Ylm.Contracts;
using Ylm.Contracts.Localization;

namespace Ylm.Core.Tests;

/// <summary>Der Agent antwortet in der Sprache, die der Server mit dem Auftrag schickt.</summary>
public class AgentLanguageTests
{
    [Fact]
    public void Requests_carry_the_language_of_the_sender()
    {
        string json;
        using (L.Use(L.English)) json = JsonSerializer.Serialize(new ResetRequest { ExpectedSerialNumber = 1 });
        using (L.Use(L.German))
        {
            Assert.Equal(L.English, JsonSerializer.Deserialize<ResetRequest>(json)!.Language);
            // Ältere Server schicken keine Sprache: dann gilt die des Agents.
            Assert.Equal(L.German, JsonSerializer.Deserialize<ResetRequest>("""{"ExpectedSerialNumber":1}""")!.Language);
        }
    }

    [Fact]
    public async Task Key_messages_follow_the_language()
    {
        var device = new SimulatedKeyDevice();
        device.Remove();
        using (L.Use(L.English)) Assert.Equal("No YubiKey plugged in.", (await device.SetPinAsync(null, "123456")).Error);
        using (L.Use(L.German)) Assert.Equal("Kein YubiKey eingesteckt.", (await device.SetPinAsync(null, "123456")).Error);
    }
}
