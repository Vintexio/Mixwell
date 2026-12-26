namespace ModAtlas.Core.Models;

/// <summary>
/// ModAtlas 自己的装备部位枚举（与 Glamourer 状态 JSON 中的 Equipment 键一一对应），
/// 供「精调」双通道染色 / 皇帝的新衣隐藏等深度操控使用，不依赖第三方 GameData 库。
/// </summary>
public enum EquipSlot
{
    MainHand,
    OffHand,
    Head,
    Body,
    Hands,
    Legs,
    Feet,
    Ears,
    Neck,
    Wrists,
    RFinger,
    LFinger,
}
