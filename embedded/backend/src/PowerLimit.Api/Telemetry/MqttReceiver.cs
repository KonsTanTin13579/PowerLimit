using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using MQTTnet.Client;

namespace PowerLimit.Api.Telemetry;

public sealed class MqttReceiver(IConfiguration config, DeviceTelemetry telemetry, ILogger<MqttReceiver> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new MqttFactory();
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(config["Mqtt:Host"], config.GetValue<int>("Mqtt:Port"))
            .WithCleanSession();
        var directory = config["SecretsDirectory"]!;
        using var root = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(directory, "ca.crt"));
        using var clientPem = X509Certificate2.CreateFromPemFile(
            Path.Combine(directory, "cert.pem"), Path.Combine(directory, "key.pem"));
        // Schannel требует импорт ключа из PKCS#12.
        using var certificate = OperatingSystem.IsWindows()
            ? X509CertificateLoader.LoadPkcs12(clientPem.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet)
            : clientPem;
        builder.WithTlsOptions(tls => tls.UseTls()
            .WithTrustChain(new X509Certificate2Collection(root))
            .WithClientCertificates(new X509Certificate2Collection(certificate)));
        var options = builder.Build();
        var subscription = factory.CreateSubscribeOptionsBuilder()
            .WithTopicFilter(f => f.WithTopic(DeviceTelemetry.Subscription))
            .Build();

        var restored = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            using var client = factory.CreateMqttClient();
            client.ApplicationMessageReceivedAsync += async args =>
            {
                var message = args.ApplicationMessage;
                try
                {
                    if (!message.Retain && !await telemetry.TryAcceptAsync(message.Topic, message.PayloadSegment.AsMemory(), stoppingToken))
                        log.LogWarning("Отклонена телеметрия из {Topic}", message.Topic);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "Не удалось обработать сообщение MQTT из {Topic}", message.Topic);
                }
            };
            try
            {
                if (!restored)
                {
                    await telemetry.RestoreAsync(stoppingToken);
                    restored = true;
                }
                var result = await client.ConnectAsync(options, stoppingToken);
                if (result.ResultCode != MqttClientConnectResultCode.Success)
                    throw new InvalidOperationException($"MQTT CONNECT: {result.ResultCode}");
                var subscribed = await client.SubscribeAsync(subscription, stoppingToken);
                if (subscribed.Items.Any(item => (int)item.ResultCode >= 128))
                    throw new InvalidOperationException("Брокер отклонил подписку");
                log.LogInformation("MQTT: подписка на {Topic} активна", DeviceTelemetry.Subscription);
                while (client.IsConnected)
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning("Телеметрия: {Reason}. Повтор через 5 секунд", ex.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
