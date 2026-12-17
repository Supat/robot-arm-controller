import AssistArmCore
import Foundation
import Observation

/// One control run: owns the `AssistController` and the telemetry recording, and publishes the
/// latest tick for the read-outs.
@MainActor
@Observable
final class ControlRunner {
    private(set) var isRunning = false
    private(set) var latest: ControlSample?
    /// The telemetry file being written, if recording.
    private(set) var currentRecording: URL?

    /// Called on the main actor for every control tick (after `latest` is set).
    @ObservationIgnored var onSample: (ControlSample) -> Void = { _ in }
    /// Called on the main actor when the controller fails; the owner should stop the run.
    @ObservationIgnored var onError: (Error) async -> Void = { _ in }

    private var controller: AssistController?
    private var telemetry: TelemetryLog?

    /// Drop the controller so the next start builds a new one. Call when the EMG source, the
    /// servo link or the model parameters change.
    func invalidate() {
        controller = nil
    }

    func update(configuration: ControlConfiguration) {
        guard let controller else { return }
        Task { await controller.update(configuration: configuration) }
    }

    func update(range: ActivationRange) {
        guard let controller else { return }
        Task { await controller.update(range: range) }
    }

    /// Start controlling. With `recordingsDirectory`, every tick is also written to a new CSV there.
    func start(pipeline: QuasiTensionPipeline, servo: ServoDriver, estimator: JointEstimator, range: ActivationRange,
               configuration: ControlConfiguration, recordingsDirectory: URL?) async throws {
        guard !isRunning else { return }
        let controller: AssistController
        if let existing = self.controller {
            controller = existing
        } else {
            controller = try await makeController(pipeline: pipeline, servo: servo, estimator: estimator,
                                                  range: range, configuration: configuration)
            self.controller = controller
        }
        await controller.update(range: range)
        await controller.update(configuration: configuration)
        if let recordingsDirectory {
            let url = recordingsDirectory.appending(path: "assist-\(Self.timestamp()).csv")
            telemetry = try TelemetryLog(url: url, channelCount: pipeline.channelCount)
            currentRecording = url
        }
        do {
            try await controller.start()
        } catch {
            try? telemetry?.finish()
            telemetry = nil
            currentRecording = nil
            throw error
        }
        isRunning = true
    }

    private func makeController(pipeline: QuasiTensionPipeline, servo: ServoDriver, estimator: JointEstimator, range: ActivationRange,
                                configuration: ControlConfiguration) async throws -> AssistController {
        let controller = try await AssistController(pipeline: pipeline, servo: servo, estimator: estimator,
                                                    range: range, configuration: configuration)
        await controller.addSampleSink { [weak self] sample in
            Task { @MainActor in self?.receive(sample) }
        }
        await controller.addErrorSink { [weak self] error in
            Task { @MainActor in await self?.onError(error) }
        }
        return controller
    }

    private func receive(_ sample: ControlSample) {
        latest = sample
        onSample(sample)
        telemetry?.write(sample)
    }

    /// Stop controlling. Returns the telemetry file that was saved, if one was being recorded;
    /// throws if the recording could not be finished (control is stopped either way).
    @discardableResult
    func stop() async throws -> URL? {
        guard isRunning, let controller else { return nil }
        isRunning = false
        await controller.stop()
        let finished = telemetry
        telemetry = nil
        currentRecording = nil
        guard let finished else { return nil }
        try finished.finish()
        return finished.url
    }

    private static func timestamp() -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        return formatter.string(from: .now)
    }
}
