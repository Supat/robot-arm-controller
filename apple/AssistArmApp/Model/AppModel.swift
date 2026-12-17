import AssistArmCore
import Foundation
import FutabaRS
import LSLEMG
import Observation
import TrignoKit
#if os(macOS)
import AppKit
#endif

/// The view model the whole UI binds to.
///
/// It holds the user's settings and coordinates the collaborators that do the work: the EMG
/// and servo links, the calibration and control runs, the model parameters and the event log.
/// Views read state through this type and call its actions; they do not reach the hardware.
@MainActor
@Observable
final class AppModel {
    typealias Phase = ConnectionPhase

    // MARK: Collaborators

    @ObservationIgnored private let settings: SettingsStore
    private let emg = EMGLink()
    private let servo = ServoLink()
    private let calibration = CalibrationRunner()
    private let control = ControlRunner()
    private let parameters: ModelParameters
    private let events = EventLog()

    // MARK: Persisted settings

    var emgKind: EMGSourceKind { didSet { settings[Settings.emgKind] = emgKind } }
    var trignoHost: String { didSet { settings[Settings.trignoHost] = trignoHost } }
    var slotFlexor: Int { didSet { settings[Settings.slotFlexor] = slotFlexor } }
    var slotExtensor: Int { didSet { settings[Settings.slotExtensor] = slotExtensor } }
    var lslStream: String { didSet { settings[Settings.lslStream] = lslStream } }
    var lslColumnFlexor: Int { didSet { settings[Settings.lslColumnFlexor] = lslColumnFlexor } }
    var lslColumnExtensor: Int { didSet { settings[Settings.lslColumnExtensor] = lslColumnExtensor } }

    var servoKind: ServoKind { didSet { settings[Settings.servoKind] = servoKind } }
    var serialPath: String { didSet { settings[Settings.serialPath] = serialPath } }
    var bridgeHost: String { didSet { settings[Settings.bridgeHost] = bridgeHost } }
    var bridgePort: Int { didSet { settings[Settings.bridgePort] = bridgePort } }

    var configuration: ControlConfiguration {
        didSet {
            settings.encode(configuration, forKey: Settings.configuration)
            control.update(configuration: configuration)
        }
    }
    var range: ActivationRange? {
        didSet {
            settings.encode(range, forKey: Settings.range)
            if let range { control.update(range: range) }
        }
    }
    var recordTelemetry: Bool { didSet { settings[Settings.recordTelemetry] = recordTelemetry } }
    var plotWindow: Double {
        didSet {
            settings[Settings.plotWindow] = plotWindow
            emg.resizeBuffers(window: plotWindow, controlRate: configuration.updateRate)
        }
    }

    /// A start or stop is in flight. Starting the stream takes a while on a slow link, and a
    /// second start during it would send the Trigno base a second START, which it rejects.
    private(set) var isSwitching = false

    // MARK: State for the views

    var emgPhase: Phase { emg.phase }
    var servoPhase: Phase { servo.phase }
    var emgConnected: Bool { emg.isConnected }
    var servoConnected: Bool { servo.isConnected }
    var sourceName: String { emg.sourceName }
    var trignoSystem: SystemInfo? { emg.trignoSystem }
    var lslStreams: [LSLStreamDescription] { emg.lslStreams }
    var buffers: PlotBuffers? { emg.buffers }
    var serialPorts: [SerialPortInfo] { servo.serialPorts }
    var zero: ServoSetup.ZeroResult? { servo.zero }

    var isCalibrating: Bool { calibration.isRunning }
    var calibrationElapsed: Double { calibration.elapsed }
    var liveRange: ActivationRange? { calibration.liveRange }
    var isControlling: Bool { control.isRunning }
    var latest: ControlSample? { control.latest }
    var currentRecording: URL? { control.currentRecording }

    var estimator: JointEstimator { parameters.estimator }
    var paramEqPath: String { parameters.equilibriumPath }
    var paramTrqPath: String { parameters.torquePath }
    var usesBundledParameters: Bool { parameters.usesBundled }

    var log: [LogEntry] { events.entries }
    var alert: String? {
        get { events.alert }
        set { events.alert = newValue }
    }

    var isBusy: Bool { isCalibrating || isControlling }
    /// Data is flowing into the plot buffers, so the plots should redraw.
    var isStreaming: Bool { emgConnected }
    var canCalibrate: Bool { emgConnected && !isControlling && !isSwitching }
    var canControl: Bool { emgConnected && servoConnected && range != nil && !isCalibrating && !isSwitching }

    static var recordingsDirectory: URL {
        URL.documentsDirectory.appending(path: "AssistArm/Recordings", directoryHint: .isDirectory)
    }

    init(settings: SettingsStore = SettingsStore()) {
        self.settings = settings
        parameters = ModelParameters(settings: settings)

        emgKind = settings[Settings.emgKind]
        trignoHost = settings[Settings.trignoHost]
        slotFlexor = settings[Settings.slotFlexor]
        slotExtensor = settings[Settings.slotExtensor]
        lslStream = settings[Settings.lslStream]
        lslColumnFlexor = settings[Settings.lslColumnFlexor]
        lslColumnExtensor = settings[Settings.lslColumnExtensor]
        servoKind = settings[Settings.servoKind]
        serialPath = settings.saved(Settings.serialPath) ?? servo.serialPorts.first?.path ?? ""
        bridgeHost = settings[Settings.bridgeHost]
        bridgePort = settings[Settings.bridgePort]
        recordTelemetry = settings[Settings.recordTelemetry]
        plotWindow = settings[Settings.plotWindow]
        range = settings.decode(ActivationRange.self, forKey: Settings.range)
        var saved = settings.decode(ControlConfiguration.self, forKey: Settings.configuration) ?? ControlConfiguration()
        // Zero offsets are per power-up, not per launch.
        saved.zeroLeft = 0
        saved.zeroRight = 0
        configuration = saved

        if let error = parameters.restoreError {
            events.note(error.withHint("Using the built-in model parameters instead."))
        }
        control.onSample = { [weak self] sample in
            guard let self else { return }
            self.emg.buffers?.push(sample, configuration: self.configuration)
        }
        control.onError = { [weak self] error in
            guard let self else { return }
            self.events.fail(error)
            await self.stopControl()
        }
    }

    /// Runs a start or stop with the calibrate and control buttons held off until it finishes.
    private func switching<T>(_ operation: () async throws -> T) async rethrows -> T {
        isSwitching = true
        defer { isSwitching = false }
        return try await operation()
    }

    // MARK: EMG source

    private var emgRequest: EMGSourceRequest {
        switch emgKind {
        case .synthetic: .synthetic
        case .trigno: .trigno(host: trignoHost, flexorSlot: slotFlexor, extensorSlot: slotExtensor)
        case .lsl: .lsl(stream: lslStream, flexorColumn: lslColumnFlexor, extensorColumn: lslColumnExtensor)
        }
    }

    func connectEMG() async {
        guard emgPhase == .disconnected else { return }
        do {
            let summary = try await emg.connect(emgRequest, plotWindow: plotWindow, controlRate: configuration.updateRate) { [weak self] values in
                // Plot normalised activation once a range exists, raw quasi-tension before.
                self?.range.map { $0.normalize(values) } ?? values
            }
            control.invalidate()
            if let summary { events.info(summary) }
            events.info("EMG source ready: \(emg.sourceName)")
        } catch {
            events.fail(error)
        }
    }

    func disconnectEMG() async {
        if isControlling { await stopControl() }
        if isCalibrating { await stopCalibration() }
        await emg.disconnect()
        control.invalidate()
        events.info("EMG source disconnected")
    }

    func refreshLSLStreams() async {
        let streams = await emg.refreshLSLStreams()
        events.info(streams.isEmpty ? "No LSL streams found" : "LSL streams: \(streams.map(\.name).joined(separator: ", "))")
    }

    // MARK: Servo

    private var servoRequest: ServoLinkRequest {
        switch servoKind {
        case .mock: .mock
        case .serial: .serial(path: serialPath)
        case .tcp: .tcp(host: bridgeHost, port: bridgePort)
        }
    }

    func refreshSerialPorts() {
        let ports = servo.refreshSerialPorts()
        if serialPath.isEmpty || !ports.contains(where: { $0.path == serialPath }) {
            serialPath = ports.first?.path ?? serialPath
        }
    }

    func connectServo() async {
        guard servoPhase == .disconnected else { return }
        do {
            guard let result = try await servo.connect(servoRequest, configuration: configuration, progress: { events.info($0) }) else { return }
            configuration.zeroLeft = result.left.position
            configuration.zeroRight = result.right.position
            control.invalidate()
            events.info(String(format: "Servos zeroed: left %.1f°, right %.1f° (%.1f V)",
                               result.left.positionDegrees, result.right.positionDegrees, result.left.volts))
        } catch {
            events.fail(error)
        }
    }

    func disconnectServo() async {
        if isControlling { await stopControl() }
        await servo.disconnect()
        control.invalidate()
        events.info("Servo link closed")
    }

    // MARK: Calibration

    func startCalibration() async {
        guard let calibrator = emg.calibrator, canCalibrate, !isCalibrating else { return }
        await switching {
            do {
                try await calibration.start(calibrator)
                events.info("Calibrating: relax, then contract each muscle fully")
            } catch {
                events.fail(error)
            }
        }
    }

    @discardableResult
    func stopCalibration() async -> ActivationRange? {
        guard isCalibrating else { return nil }
        return await switching {
            guard let result = await calibration.stop() else { return nil }
            range = result
            events.info("Calibrated: " + (0..<result.channelCount).map {
                String(format: "ch%d %.3g…%.3g", $0 + 1, result.minimum[$0], result.maximum[$0])
            }.joined(separator: ", "))
            return result
        }
    }

    func clearCalibration() {
        range = nil
    }

    // MARK: Control

    func startControl() async {
        guard let pipeline = emg.pipeline, let driver = servo.driver, let range, canControl, !isControlling else { return }
        await switching {
            do {
                emg.buffers?.clearControl()
                try await control.start(pipeline: pipeline, servo: driver, estimator: estimator, range: range, configuration: configuration,
                                        recordingsDirectory: recordTelemetry ? Self.recordingsDirectory : nil)
                events.info("Controlling (\(configuration.stiffness.mode.title), threshold \(Int(configuration.stiffness.threshold)))")
            } catch {
                events.fail(error)
            }
        }
    }

    func stopControl() async {
        guard isControlling else { return }
        await switching {
            do {
                if let saved = try await control.stop() { events.info("Saved \(saved.lastPathComponent)") }
            } catch {
                events.fail(error)
            }
            events.info("Stopped")
        }
    }

    func revealRecordings() {
        try? FileManager.default.createDirectory(at: Self.recordingsDirectory, withIntermediateDirectories: true)
        #if os(macOS)
        NSWorkspace.shared.open(Self.recordingsDirectory)
        #endif
    }

    // MARK: Model parameters

    /// Lets the user pick the legacy `parameter/` folder or the two files `param_eq.txt` and `param_trq.txt`.
    func chooseParameterFiles() {
        do {
            guard let files = try ModelParameters.chooseFiles() else { return }
            loadParameters(equilibrium: files.equilibrium, torque: files.torque)
        } catch {
            events.fail(error)
        }
    }

    func loadParameters(equilibrium: URL, torque: URL) {
        do {
            let summary = try parameters.load(equilibrium: equilibrium, torque: torque)
            control.invalidate()   // the next start uses the new model
            events.info(summary)
        } catch {
            events.fail(error)
        }
    }

    func useBundledParameters() {
        parameters.useBundled()
        control.invalidate()
        events.info("Using the built-in legacy model parameters")
    }

    // MARK: Log

    func info(_ text: String) { events.info(text) }
    func fail(_ error: Error) { events.fail(error) }
}
