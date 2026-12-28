# 隐私与设备标识

Noqaro 通过 `IExtensionInfo` 向扩展暴露隐私合规的遥测信号。

## 匿名设备标识（`DeviceId`）

```csharp
string deviceId = extensionInfo.DeviceId.CurrentValue;
```

- 每个扩展获得相互独立、不可跨扩展关联的 UUIDv8 标识。
- 用户可在 **设置 → 隐私** 重置所有扩展的设备标识；缓存该值时应订阅 `extensionInfo.DeviceId`。

## 全局隐私控制（`GlobalPrivacyControl`）

```csharp
bool optOut = extensionInfo.GlobalPrivacyControl.CurrentValue;
```

- 默认为 `true`（声明用户拒绝出售或共享个人数据）。
- 启用任何可选遥测或第三方数据共享前，应先检查并响应此响应式属性。
