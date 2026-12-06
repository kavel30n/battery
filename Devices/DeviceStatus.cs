using System;

namespace SarjTray.Devices;

public enum DeviceKind { Headset, Mouse, Keyboard, Gamepad, Phone, Other }

public enum PowerState
{
    /// <summary>Pil kullanılıyor.</summary>
    Discharging,
    /// <summary>Şarj oluyor.</summary>
    Charging,
    /// <summary>Şarjda ve tam dolu.</summary>
    Full,
    /// <summary>Alıcı takılı ama cihaz kapalı.</summary>
    Off,
    /// <summary>Cihaz uykuda, yanıt vermiyor (son bilinen değer gösterilir).</summary>
    Asleep,
    /// <summary>Bluetooth cihazı eşleşmiş ama şu an bağlı değil.</summary>
    Disconnected,
}

public sealed record DeviceStatus(
    string Id,
    string Name,
    DeviceKind Kind,
    int? Level,
    PowerState State,
    bool Rechargeable,
    string Source,
    string? Note = null,
    DateTime? LevelTime = null)
{
    public bool IsActive => State is PowerState.Discharging or PowerState.Charging or PowerState.Full;
    public bool IsCharging => State is PowerState.Charging or PowerState.Full;
}
