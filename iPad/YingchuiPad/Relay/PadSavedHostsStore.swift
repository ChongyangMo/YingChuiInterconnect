import Foundation
import YingchuiProtocol

struct PadSavedHost: Codable, Equatable, Sendable {
    let hostID: String
    let name: String
    let platform: String
}

/// 持久化已配对主机元数据，用于离开局域网时长期保留并快速重连（不含密钥）。
final class PadSavedHostsStore: @unchecked Sendable {
    private static let defaultsKey = "YingchuiSavedHostsV1"
    private let lock = NSLock()
    private var hosts: [String: PadSavedHost] = [:]

    init() {
        loadFromDisk()
    }

    func all() -> [PadSavedHost] {
        lock.lock()
        defer { lock.unlock() }
        return Array(hosts.values)
    }

    func save(hostID: String, name: String, platform: RemoteHostPlatform) {
        let normalizedID = hostID.uppercased()
        guard UUID(uuidString: normalizedID) != nil, !name.isEmpty else { return }
        lock.lock()
        hosts[normalizedID] = PadSavedHost(hostID: normalizedID, name: name, platform: platform.rawValue)
        let snapshot = Array(hosts.values)
        lock.unlock()
        persist(snapshot)
    }

    func seedIfMissing(hostID: String?, name: String?) {
        guard let hostID, let name, !hostID.isEmpty, !name.isEmpty else { return }
        let normalizedID = hostID.uppercased()
        guard UUID(uuidString: normalizedID) != nil else { return }
        lock.lock()
        if hosts[normalizedID] == nil {
            hosts[normalizedID] = PadSavedHost(hostID: normalizedID, name: name, platform: RemoteHostPlatform.mac.rawValue)
            let snapshot = Array(hosts.values)
            lock.unlock()
            persist(snapshot)
            return
        }
        lock.unlock()
    }

    func remove(hostID: String) {
        let normalizedID = hostID.uppercased()
        lock.lock()
        hosts.removeValue(forKey: normalizedID)
        let snapshot = Array(hosts.values)
        lock.unlock()
        persist(snapshot)
    }

    func removeAll() {
        lock.lock()
        hosts.removeAll()
        lock.unlock()
        persist([])
    }

    private func fileURL() throws -> URL {
        let directory = try FileManager.default.url(
            for: .applicationSupportDirectory,
            in: .userDomainMask,
            appropriateFor: nil,
            create: true
        )
        .appendingPathComponent(Bundle.main.bundleIdentifier ?? "com.yingchui.interconnect.pad")
        .appendingPathComponent("Transport")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        return directory.appendingPathComponent("saved-hosts.json")
    }

    private func loadFromDisk() {
        var loaded: [PadSavedHost] = []
        if let url = try? fileURL(),
           let data = try? Data(contentsOf: url),
           let list = try? JSONDecoder().decode([PadSavedHost].self, from: data) {
            loaded.append(contentsOf: list)
        }
        if let data = UserDefaults.standard.data(forKey: Self.defaultsKey),
           let list = try? JSONDecoder().decode([PadSavedHost].self, from: data) {
            loaded.append(contentsOf: list)
        }
        lock.lock()
        for item in loaded {
            hosts[item.hostID.uppercased()] = item
        }
        lock.unlock()
    }

    private func persist(_ list: [PadSavedHost]) {
        guard let data = try? JSONEncoder().encode(list) else { return }
        UserDefaults.standard.set(data, forKey: Self.defaultsKey)
        if let url = try? fileURL() {
            try? data.write(to: url, options: .atomic)
        }
    }
}
