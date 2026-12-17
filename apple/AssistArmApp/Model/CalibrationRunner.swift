import AssistArmCore
import Foundation
import Observation

/// One activation-range calibration: starts the calibrator, publishes progress while the user
/// relaxes and contracts, and returns the range when stopped.
@MainActor
@Observable
final class CalibrationRunner {
    private(set) var isRunning = false
    private(set) var elapsed: Double = 0
    /// The range collected so far, for showing while calibration runs.
    private(set) var liveRange: ActivationRange?

    private var calibrator: ActivationCalibrator?
    private var monitor: Task<Void, Never>?

    func start(_ calibrator: ActivationCalibrator) async throws {
        guard !isRunning else { return }
        try await calibrator.start()
        self.calibrator = calibrator
        isRunning = true
        elapsed = 0
        liveRange = nil
        monitor = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(200))
                guard let self, self.isRunning else { return }
                let progress = await calibrator.progress
                self.elapsed = progress.elapsed
                self.liveRange = progress.range
            }
        }
    }

    /// Stop and return the calibrated range, or nil if calibration was not running.
    func stop() async -> ActivationRange? {
        guard isRunning, let calibrator else { return nil }
        monitor?.cancel()
        monitor = nil
        isRunning = false
        let result = await calibrator.stop()
        self.calibrator = nil
        liveRange = nil
        return result
    }
}
