import AssistArmCore
import Foundation
import FutabaRS
import Observation

enum ServoKind: String, CaseIterable, Identifiable, Codable, SettingValue {
    case serial, tcp, mock
    var id: String { rawValue }
    var title: String {
        switch self {
        case .serial: "Serial (USB)"
        case .tcp: "TCP bridge"
        case .mock: "Simulated"
        }
    }
}

/// Which servo bus to open, with the settings that kind needs.
enum ServoLinkRequest {
    case mock
    case serial(path: String)
    case tcp(host: String, port: Int)

    func makeDriver() throws -> ServoDriver {
        switch self {
        case .mock: MockServoDriver()
        case .serial(let path): FutabaRSServoDriver(transport: try ServoTransports.make(path))
        case .tcp(let host, let port): FutabaRSServoDriver(transport: TCPServoTransport(host: host, port: UInt16(clamping: port)))
        }
    }
}

/// The servo side of the app: the open bus and the resting angles read when it was zeroed.
@MainActor
@Observable
final class ServoLink {
    private(set) var phase: ConnectionPhase = .disconnected
    private(set) var name = ""
    private(set) var zero: ServoSetup.ZeroResult?
    private(set) var serialPorts: [SerialPortInfo] = SerialPortInfo.available()
    private(set) var driver: ServoDriver?

    var isConnected: Bool { phase == .connected }

    @discardableResult
    func refreshSerialPorts() -> [SerialPortInfo] {
        serialPorts = SerialPortInfo.available()
        return serialPorts
    }

    /// Open the bus and zero the servos with the arm at rest. `progress` receives a line for
    /// the log once the bus is open, before the (slower) zeroing starts.
    func connect(_ request: ServoLinkRequest, configuration: ControlConfiguration,
                 progress: (String) -> Void = { _ in }) async throws -> ServoSetup.ZeroResult? {
        guard phase == .disconnected else { return nil }
        phase = .connecting
        let driver: ServoDriver
        do {
            driver = try request.makeDriver()
        } catch {
            phase = .disconnected
            throw error
        }
        do {
            try await driver.open()
            progress("Servo link open: \(driver.name). Zeroing…")
            let result = try await ServoSetup.zero(driver, configuration: configuration)
            zero = result
            self.driver = driver
            name = driver.name
            phase = .connected
            return result
        } catch {
            await driver.close()
            phase = .disconnected
            throw error
        }
    }

    func disconnect() async {
        await driver?.close()
        driver = nil
        zero = nil
        phase = .disconnected
    }
}
