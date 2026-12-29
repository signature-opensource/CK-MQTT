using NUnit.Framework;
using Shouldly;

namespace CK.MQTT.Client.Tests;

public class MQTTClientFactoryTests
{
    [Test]
    public void factory_build_exposes_OnMessage_and_IMQTT3Client()
    {
        var client = MQTTClient.Factory.Build();

        client.ShouldBeAssignableTo<IMQTT3Client>();
        client.ShouldBeOfType<MQTTClientAgent>();
        client.OnMessage.Simple.ShouldNotBeNull();
        client.OnMessage.RefCounted.ShouldNotBeNull();
        client.OnConnectionChange.ShouldNotBeNull();
    }
}
