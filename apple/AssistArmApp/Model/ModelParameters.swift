import AssistArmCore
import Foundation
import Observation
#if os(macOS)
import AppKit
import UniformTypeIdentifiers
#endif

/// The joint model in use: the built-in legacy parameter set, or a subject's `param_eq.txt`
/// and `param_trq.txt`. Remembers the chosen files between launches.
@MainActor
@Observable
final class ModelParameters {
    private(set) var estimator: JointEstimator
    /// Paths of the subject's parameter files; empty means the built-in legacy set.
    private(set) var equilibriumPath: String
    private(set) var torquePath: String

    private let settings: SettingsStore

    var usesBundled: Bool { equilibriumPath.isEmpty && torquePath.isEmpty }

    /// Restores the saved choice. If the saved files can no longer be read, falls back to the
    /// built-in set and reports why through `restoreError`.
    init(settings: SettingsStore) {
        self.settings = settings
        estimator = Self.bundled()
        equilibriumPath = settings[Settings.paramEqPath]
        torquePath = settings[Settings.paramTrqPath]
        guard !(equilibriumPath.isEmpty && torquePath.isEmpty) else { return }
        do {
            estimator = try JointEstimator(equilibriumURL: URL(filePath: equilibriumPath), torqueURL: URL(filePath: torquePath))
        } catch {
            restoreError = error
            remember(equilibrium: "", torque: "")
        }
    }

    /// Why the saved parameter files could not be reloaded at launch, if they could not.
    @ObservationIgnored private(set) var restoreError: Error?

    private static func bundled() -> JointEstimator {
        // The bundled files ship with the package; the fallback only keeps the app launchable
        // if the resource bundle is damaged.
        (try? JointEstimator.legacyDefault()) ?? JointEstimator(
            equilibriumModel: try! SingleJointModel(channelCount: 2, parameters: [0, 0, 0, 0, 0, -1, 0, 0, 0]),
            stiffnessModel: try! SingleJointModel(channelCount: 2, parameters: [0, 0, 0, 0, 0, -1, -1, -1, 0]))
    }

    private func remember(equilibrium: String, torque: String) {
        equilibriumPath = equilibrium
        torquePath = torque
        settings[Settings.paramEqPath] = equilibrium
        settings[Settings.paramTrqPath] = torque
    }

    /// Load a subject's parameter pair. Returns a line for the log.
    func load(equilibrium: URL, torque: URL) throws -> String {
        estimator = try JointEstimator(equilibriumURL: equilibrium, torqueURL: torque)
        remember(equilibrium: equilibrium.path, torque: torque.path)
        let s = estimator.summary
        return String(format: "Model parameters loaded from %@: rest %.1f°, flexor %.1f°, extensor %.1f°",
                      equilibrium.deletingLastPathComponent().path, s.rest, s.perMuscle[0], s.perMuscle[1])
    }

    func useBundled() {
        estimator = Self.bundled()
        remember(equilibrium: "", torque: "")
    }

    /// Ask the user for the legacy `parameter/` folder, or for the two files. Returns nil if
    /// the panel was cancelled; throws if the selection does not identify both files.
    static func chooseFiles() throws -> (equilibrium: URL, torque: URL)? {
        #if os(macOS)
        let panel = NSOpenPanel()
        panel.title = "Choose model parameters"
        panel.message = "Select the folder containing param_eq.txt and param_trq.txt, or both files."
        panel.canChooseDirectories = true
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = true
        panel.allowedContentTypes = [.plainText]
        guard panel.runModal() == .OK else { return nil }
        let urls = panel.urls
        var equilibrium: URL?, torque: URL?
        if urls.count == 1, (try? urls[0].resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
            equilibrium = urls[0].appending(path: JointEstimator.equilibriumFileName)
            torque = urls[0].appending(path: JointEstimator.torqueFileName)
        } else {
            for url in urls {
                let name = url.lastPathComponent.lowercased()
                if name.contains("eq") {
                    equilibrium = url
                } else if name.contains("trq") || name.contains("torque") || name.contains("stiff") {
                    torque = url
                }
            }
        }
        guard let equilibrium, let torque else {
            throw ModelError.badParameterFile("pick the parameter folder, or both files (names containing \"eq\" and \"trq\")")
        }
        return (equilibrium, torque)
        #else
        return nil
        #endif
    }
}
