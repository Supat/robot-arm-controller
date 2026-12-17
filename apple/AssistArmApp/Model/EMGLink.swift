import AssistArmCore
import Foundation
import LSLEMG
import Observation
import TrignoEMG
import TrignoKit

enum EMGSourceKind: String, CaseIterable, Identifiable, Codable, SettingValue {
    case trigno, lsl, synthetic
    var id: String { rawValue }
    var title: String {
        switch self {
        case .trigno: "Trigno SDK"
        case .lsl: "LSL inlet"
        case .synthetic: "Synthetic"
        }
    }
}

enum ConnectionPhase: Equatable { case disconnected, connecting, connected }

/// Which EMG source to open, with the settings that kind needs.
enum EMGSourceRequest {
    case synthetic
    case trigno(host: String, flexorSlot: Int, extensorSlot: Int)
    case lsl(stream: String, flexorColumn: Int, extensorColumn: Int)

    /// An opened source and what has to be closed again with it.
    struct Opened {
        let source: EMGSource
        var session: TrignoSession?
        var system: SystemInfo?
        /// One line for the log describing what was opened.
        var summary: String?
    }

    /// Open the source. Nothing is streaming yet when this returns.
    func open() async throws -> Opened {
        switch self {
        case .synthetic:
            return Opened(source: SyntheticEMGSource())
        case .trigno(let host, let flexor, let extensor):
            let session = TrignoSession(host: host.trimmingCharacters(in: .whitespaces))
            let system = try await session.open()
            guard let columns = TrignoEMGSource.columns(forSlots: [flexor, extensor], in: system) else {
                await session.close()
                let active = system.sensors.map { String($0.slot) }.joined(separator: ", ")
                throw ControllerError.channelMismatch(source: system.sensors.count, model: 2).withHint(
                    "Sensors \(flexor) and \(extensor) must be paired and on. Active slots: \(active.isEmpty ? "none" : active).")
            }
            return Opened(source: TrignoEMGSource(session: session, system: system, columns: columns), session: session, system: system,
                          summary: "Trigno \(system.baseSerial): sensors \(flexor) (flexor) and \(extensor) (extensor), \(Int(system.emgRate)) Hz")
        case .lsl(let stream, let flexor, let extensor):
            return Opened(source: LSLEMGSource(streamName: stream, columns: [flexor, extensor]),
                          summary: "LSL inlet \"\(stream)\" columns \(flexor), \(extensor)")
        }
    }
}

/// The EMG side of the app: one open source, its quasi-tension pipeline, and the plot buffers
/// the pipeline feeds. The stream runs for as long as the link is connected.
@MainActor
@Observable
final class EMGLink {
    private(set) var phase: ConnectionPhase = .disconnected
    private(set) var sourceName = ""
    private(set) var trignoSystem: SystemInfo?
    private(set) var lslStreams: [LSLStreamDescription] = []
    private(set) var buffers: PlotBuffers?

    private(set) var pipeline: QuasiTensionPipeline?
    private(set) var calibrator: ActivationCalibrator?
    private var source: EMGSource?
    private var session: TrignoSession?

    var isConnected: Bool { phase == .connected }

    /// Open the requested source and start streaming into the plot buffers.
    ///
    /// `plotValues` turns a quasi-tension sample into what the activation plot shows
    /// (normalised activation once a range exists, raw quasi-tension before).
    /// Returns a line for the log, if the source has something to say about itself.
    @discardableResult
    func connect(_ request: EMGSourceRequest, plotWindow: Double, controlRate: Double,
                 plotValues: @escaping @MainActor ([Double]) -> [Double]) async throws -> String? {
        guard phase == .disconnected else { return nil }
        phase = .connecting
        do {
            let opened = try await request.open()
            session = opened.session
            trignoSystem = opened.system
            source = opened.source
            sourceName = opened.source.name

            let pipeline = QuasiTensionPipeline(source: opened.source)
            let buffers = PlotBuffers(channelCount: opened.source.channelCount, emgRate: opened.source.sampleRate,
                                      qtRate: pipeline.outputRate, controlRate: controlRate, window: plotWindow)
            await pipeline.addRawSink { block in buffers.emg.push(block: block) }
            await pipeline.addQuasiTensionSink { sample in
                Task { @MainActor in buffers.activation.push(plotValues(sample.values).map { Float($0) }) }
            }
            self.pipeline = pipeline
            self.buffers = buffers
            calibrator = await ActivationCalibrator(pipeline: pipeline)
            // Stream for as long as the source is connected. Calibration and control then only
            // join the running stream; stopping and restarting the Trigno base between them
            // costs several seconds and can deliver the first samples late, in one burst.
            try await pipeline.start()
            phase = .connected
            return opened.summary
        } catch {
            await session?.close()
            reset()
            throw error
        }
    }

    func disconnect() async {
        await pipeline?.stop()
        await session?.close()
        reset()
    }

    /// Forget the connection. The plot buffers are kept so the last traces stay on screen.
    private func reset() {
        session = nil
        source = nil
        pipeline = nil
        calibrator = nil
        trignoSystem = nil
        phase = .disconnected
    }

    func resizeBuffers(window: Double, controlRate: Double) {
        guard let source, let pipeline, let buffers else { return }
        buffers.resize(window: window, emgRate: source.sampleRate, qtRate: pipeline.outputRate, controlRate: controlRate)
    }

    /// Look for LSL outlets on the network.
    @discardableResult
    func refreshLSLStreams() async -> [LSLStreamDescription] {
        let streams = await Task.detached { LSLEMGSource.resolveAll(timeout: 1.5) }.value
        lslStreams = streams
        return streams
    }
}
