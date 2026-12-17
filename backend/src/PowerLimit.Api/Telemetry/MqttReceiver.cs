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
        if (!string.IsNullOrEmpty(config["Mqtt:Username"]))
            builder.WithCredentials(config["Mqtt:Username"], config["Mqtt:Password"]);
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
                catch (Npgsql.NpgsqlException ex)
                {
                    log.LogError(ex, "Ошибка записи телеметрии в PostgreSQL для {Topic}", message.Topic);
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
