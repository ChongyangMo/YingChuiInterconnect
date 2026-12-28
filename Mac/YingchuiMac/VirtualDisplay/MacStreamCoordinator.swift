import AppKit
import CoreGraphics
import Foundation
import YingchuiProtocol

/// 管理与 MacStream 的显示器互斥：开始回传时自动停止 MacStream，停止回传或退出应用后自动重启。
final class MacStreamCoordinator: @unchecked Sendable {
    private static let launchAgentLabel = "local.macstream.agent"
    private static let launchAgentPlist = "/Library/LaunchAgents/local.macstream.agent.plist"
    private static let defaultAppPath = "/Applications/MacStream.app"

    private struct SuspendedState: Codable {
        enum Mode: String, Codable {
            case launchAgent
            case application
        }
        let mode: Mode
        let path: String
    }

    private let lock = NSLock()
    private let log: DiagnosticEventLog
    private let stateURL: URL?
    private var suspendedState: SuspendedState?

    init(log: DiagnosticEventLog, persistState: Bool = true) {
        self.log = log
        if persistState {
            let dir = try? FileManager.default.url(
                for: .applicationSupportDirectory,
                in: .userDomainMask,
                appropriateFor: nil,
                create: true
            )
            .appendingPathComponent(Bundle.main.bundleIdentifier ?? "com.yingchui.interconnect.mac")
            .appendingPathComponent("VirtualDisplay")
            if let dir {
                try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
                self.stateURL = dir.appendingPathComponent("macstream-suspended.json")
            } else {
                self.stateURL = nil
            }
        } else {
            self.stateURL = nil
        }
        if let loaded = loadPersistedState() {
            self.suspendedState = loaded
        }
    }

    /// 若 MacStream 正在运行或占用虚拟屏，立即停止并等待其虚拟屏释放。
    func suspendIfNeeded() throws {
        try lock.withLock {
            let hasVirtualDisplay = (try? MacDisplayRouting.onlineDisplays().contains(where: MacDisplayRouting.isMacStreamDisplay)) ?? false
            let agentLoaded = isLaunchAgentLoaded()
            let userProcessesRunning = hasUserMacStreamProcess()
            guard hasVirtualDisplay || agentLoaded || userProcessesRunning else { return }

            let mode: SuspendedState
            if agentLoaded || FileManager.default.fileExists(atPath: Self.launchAgentPlist) {
                mode = SuspendedState(mode: .launchAgent, path: Self.launchAgentPlist)
            } else {
                let appPath = runningMacStreamAppPath() ?? Self.defaultAppPath
                mode = SuspendedState(mode: .application, path: appPath)
            }

            if suspendedState == nil {
                suspendedState = mode
                savePersistedState(mode)
            }

            log.record("检测到 MacStream 正在运行，正在停止并释放虚拟显示器")
            let uid = getuid()
            if mode.mode == .launchAgent {
                _ = runProcess("/bin/launchctl", arguments: ["bootout", "gui/\(uid)/\(Self.launchAgentLabel)"])
            }
            if hasUserMacStreamProcess() {
                _ = runProcess("/usr/bin/pkill", arguments: ["-TERM", "-u", "\(uid)", "-x", "MacStream"])
                waitUntil(timeout: 1.5) { !self.hasUserMacStreamProcess() }
            }
            if hasUserMacStreamProcess() {
                log.record("MacStream 未响应普通退出，正在强制结束进程")
                _ = runProcess("/usr/bin/pkill", arguments: ["-KILL", "-u", "\(uid)", "-x", "MacStream"])
                waitUntil(timeout: 1.5) { !self.hasUserMacStreamProcess() }
            }

            let released = waitUntil(timeout: 6.0) {
                ((try? MacDisplayRouting.onlineDisplays().contains(where: MacDisplayRouting.isMacStreamDisplay)) ?? false) == false
            }
            if !released {
                throw MacStreamCoordinatorError.displayStillOccupied
            }
            log.record("已停止 MacStream 并释放虚拟显示器")
        }
    }

    /// 在回传结束或应用退出后自动重启此前被暂停的 MacStream。
    func resumeIfSuspended() {
        lock.withLock {
            guard let state = suspendedState else { return }
            let uid = getuid()
            let succeeded: Bool
            switch state.mode {
            case .launchAgent:
                if FileManager.default.fileExists(atPath: state.path) {
                    let boot = runProcess("/bin/launchctl", arguments: ["bootstrap", "gui/\(uid)", state.path])
                    if boot == 0 {
                        succeeded = true
                    } else {
                        succeeded = runProcess("/bin/launchctl", arguments: ["kickstart", "gui/\(uid)/\(Self.launchAgentLabel)"]) == 0
                            || isLaunchAgentLoaded()
                    }
                } else {
                    succeeded = runProcess("/usr/bin/open", arguments: ["-a", Self.defaultAppPath]) == 0
                }
            case .application:
                let target = FileManager.default.fileExists(atPath: state.path) ? state.path : Self.defaultAppPath
                succeeded = runProcess("/usr/bin/open", arguments: ["-a", target]) == 0
            }

            if succeeded {
                suspendedState = nil
                clearPersistedState()
                log.record("已自动重启 MacStream")
            } else {
                log.record("自动重启 MacStream 失败，请手动检查 MacStream 状态")
            }
        }
    }

    private func isLaunchAgentLoaded() -> Bool {
        let uid = getuid()
        return runProcess("/bin/launchctl", arguments: ["print", "gui/\(uid)/\(Self.launchAgentLabel)"]) == 0
    }

    private func hasUserMacStreamProcess() -> Bool {
        let uid = getuid()
        return runProcess("/usr/bin/pgrep", arguments: ["-u", "\(uid)", "-x", "MacStream"]) == 0
    }

    private func runningMacStreamAppPath() -> String? {
        for app in NSWorkspace.shared.runningApplications {
            if app.localizedName == "MacStream" || app.executableURL?.lastPathComponent == "MacStream" {
                if let path = app.bundleURL?.path { return path }
            }
        }
        return nil
    }

    @discardableResult
    private func runProcess(_ executable: String, arguments: [String]) -> Int32 {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        do {
            try process.run()
            process.waitUntilExit()
            return process.terminationStatus
        } catch {
            return -1
        }
    }

    @discardableResult
    private func waitUntil(timeout: TimeInterval, condition: () -> Bool) -> Bool {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            if condition() { return true }
            Thread.sleep(forTimeInterval: 0.15)
        }
        return condition()
    }

    private func loadPersistedState() -> SuspendedState? {
        guard let stateURL,
              let data = try? Data(contentsOf: stateURL),
              let state = try? JSONDecoder().decode(SuspendedState.self, from: data) else {
            return nil
        }
        return state
    }

    private func savePersistedState(_ state: SuspendedState) {
        guard let stateURL, let data = try? JSONEncoder().encode(state) else { return }
        try? data.write(to: stateURL, options: .atomic)
    }

    private func clearPersistedState() {
        guard let stateURL else { return }
        try? FileManager.default.removeItem(at: stateURL)
    }
}

private enum MacStreamCoordinatorError: LocalizedError {
    case displayStillOccupied

    var errorDescription: String? {
        switch self {
        case .displayStillOccupied:
            return "已尝试停止 MacStream，但虚拟显示器尚未释放，请稍后重试"
        }
    }
}

private extension NSLock {
    func withLock<T>(_ body: () throws -> T) rethrows -> T {
        lock()
        defer { unlock() }
        return try body()
    }
}
