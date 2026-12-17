import Foundation
import Observation

struct LogEntry: Identifiable {
    let id = UUID()
    let time = Date()
    let text: String
    let isError: Bool
}

/// What the app tells the user: a rolling log, and the latest error as an alert.
@MainActor
@Observable
final class EventLog {
    private(set) var entries: [LogEntry] = []
    /// Text of the error alert on screen, or nil when there is none.
    var alert: String?

    private let capacity = 300

    func info(_ text: String) {
        append(LogEntry(text: text, isError: false))
    }

    /// Log an error without interrupting the user.
    func note(_ error: Error) {
        append(LogEntry(text: Self.describe(error), isError: true))
    }

    /// Log an error and show it as an alert.
    func fail(_ error: Error) {
        let text = Self.describe(error)
        append(LogEntry(text: text, isError: true))
        alert = text
    }

    private func append(_ entry: LogEntry) {
        entries.append(entry)
        if entries.count > capacity { entries.removeFirst(entries.count - capacity) }
    }

    nonisolated static func describe(_ error: Error) -> String {
        (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
    }
}

/// Wraps an error with a hint for the user.
struct HintedError: LocalizedError {
    let base: Error
    let hint: String
    var errorDescription: String? { EventLog.describe(base) + " " + hint }
}

extension Error {
    func withHint(_ hint: String) -> HintedError { HintedError(base: self, hint: hint) }
}
