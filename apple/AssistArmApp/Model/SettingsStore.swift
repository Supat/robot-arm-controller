import Foundation

/// A persisted setting: its `UserDefaults` key and the value used until one is saved.
struct SettingKey<Value: Sendable>: Sendable {
    let name: String
    let defaultValue: Value

    init(_ name: String, default defaultValue: Value) {
        self.name = name
        self.defaultValue = defaultValue
    }
}

/// A value `UserDefaults` can hold directly.
protocol SettingValue: Sendable {
    static func read(_ name: String, from defaults: UserDefaults) -> Self?
    func write(_ name: String, to defaults: UserDefaults)
}

extension SettingValue {
    static func read(_ name: String, from defaults: UserDefaults) -> Self? { defaults.object(forKey: name) as? Self }
    func write(_ name: String, to defaults: UserDefaults) { defaults.set(self, forKey: name) }
}

extension String: SettingValue {}
extension Int: SettingValue {}
extension Double: SettingValue {}
extension Bool: SettingValue {}

/// Enums are stored by raw value.
extension SettingValue where Self: RawRepresentable, RawValue == String {
    static func read(_ name: String, from defaults: UserDefaults) -> Self? {
        defaults.string(forKey: name).flatMap(Self.init(rawValue:))
    }
    func write(_ name: String, to defaults: UserDefaults) { defaults.set(rawValue, forKey: name) }
}

/// Typed access to the app's saved settings, so the model does not spell out `UserDefaults`
/// keys and conversions for every property.
struct SettingsStore: @unchecked Sendable {
    let defaults: UserDefaults

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
    }

    subscript<Value: SettingValue>(key: SettingKey<Value>) -> Value {
        get { Value.read(key.name, from: defaults) ?? key.defaultValue }
        nonmutating set { newValue.write(key.name, to: defaults) }
    }

    /// The saved value, or nil when nothing has been saved under this key.
    func saved<Value: SettingValue>(_ key: SettingKey<Value>) -> Value? {
        Value.read(key.name, from: defaults)
    }

    /// Structured values are stored as JSON.
    func decode<Value: Decodable>(_ type: Value.Type, forKey name: String) -> Value? {
        defaults.data(forKey: name).flatMap { try? JSONDecoder().decode(type, from: $0) }
    }

    func encode<Value: Encodable>(_ value: Value?, forKey name: String) {
        if let value, let data = try? JSONEncoder().encode(value) {
            defaults.set(data, forKey: name)
        } else {
            defaults.removeObject(forKey: name)
        }
    }
}

/// The keys the app saves. Names are the ones already on users' machines; do not rename them.
enum Settings {
    static let emgKind = SettingKey("emgKind", default: EMGSourceKind.trigno)
    static let trignoHost = SettingKey("trignoHost", default: "192.168.1.50")
    static let slotFlexor = SettingKey("slotFlexor", default: 1)
    static let slotExtensor = SettingKey("slotExtensor", default: 2)
    static let lslStream = SettingKey("lslStream", default: "Delsys")
    static let lslColumnFlexor = SettingKey("lslColumnFlexor", default: 0)
    static let lslColumnExtensor = SettingKey("lslColumnExtensor", default: 1)

    static let servoKind = SettingKey("servoKind", default: ServoKind.serial)
    static let serialPath = SettingKey("serialPath", default: "")
    static let bridgeHost = SettingKey("bridgeHost", default: "192.168.1.60")
    static let bridgePort = SettingKey("bridgePort", default: 5000)

    static let recordTelemetry = SettingKey("recordTelemetry", default: true)
    static let plotWindow = SettingKey("plotWindow", default: 5.0)
    static let paramEqPath = SettingKey("paramEqPath", default: "")
    static let paramTrqPath = SettingKey("paramTrqPath", default: "")

    /// JSON-encoded `ControlConfiguration` and `ActivationRange`.
    static let configuration = "configuration"
    static let range = "range"
}
