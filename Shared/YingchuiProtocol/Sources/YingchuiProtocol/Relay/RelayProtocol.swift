import Foundation

public enum RelayFrameKind: UInt8, Sendable {
    case control = 2
    case video = 3
    case audio = 4
    case ping = 5
    case pong = 6
    case videoBatch = 7
}

public struct RelayPacket: Sendable {
    public let kind: RelayFrameKind
    public let payload: Data

    public init(kind: RelayFrameKind, payload: Data) {
        self.kind = kind
        self.payload = payload
    }
}

public enum RelayError: LocalizedError, Sendable {
    case invalidConfiguration(String)
    case invalidRemoteCode
    case invalidFrame
    case serverError(String)
    case networkError(String)
    case hostOffline

    public var errorDescription: String? {
        switch self {
        case .invalidConfiguration(let detail): detail
        case .invalidRemoteCode: "远程码格式无效，请输入 8 位字母数字"
        case .invalidFrame: "中继数据帧无效或超出大小限制"
        case .serverError(let message): message
        case .networkError(let detail): detail
        case .hostOffline: "目标电脑当前未在线"
        }
    }
}

public enum RelayFrameCodec {
    public static let maximumPayload = 65_536

    public static func encode(_ packet: RelayPacket) throws -> Data {
        if packet.kind == .control || packet.kind == .video || packet.kind == .videoBatch || packet.kind == .audio {
            guard !packet.payload.isEmpty, packet.payload.count <= maximumPayload else {
                throw RelayError.invalidFrame
            }
        } else {
            guard packet.payload.count <= 64 else { throw RelayError.invalidFrame }
        }
        var data = Data(capacity: 1 + packet.payload.count)
        data.append(packet.kind.rawValue)
        data.append(packet.payload)
        return data
    }

    public static func decode(_ data: Data) throws -> RelayPacket {
        guard let first = data.first,
              data.count <= maximumPayload + 1,
              let kind = RelayFrameKind(rawValue: first) else {
            throw RelayError.invalidFrame
        }
        let payload = data.count > 1 ? Data(data.dropFirst()) : Data()
        if (kind == .control || kind == .video || kind == .videoBatch || kind == .audio), payload.isEmpty {
            throw RelayError.invalidFrame
        }
        return RelayPacket(kind: kind, payload: payload)
    }

    public static func unpackVideoBatch(_ payload: Data) -> [Data]? {
        var datagrams: [Data] = []
        var offset = payload.startIndex
        while offset < payload.endIndex {
            guard offset + 2 <= payload.endIndex else { return nil }
            let length = (Int(payload[offset]) << 8) | Int(payload[offset + 1])
            offset += 2
            guard length > 0, offset + length <= payload.endIndex else { return nil }
            datagrams.append(Data(payload[offset..<(offset + length)]))
            offset += length
        }
        return datagrams.isEmpty ? nil : datagrams
    }
}

public enum RelayRemoteCode {
    private static let alphabet = Set("23456789ABCDEFGHJKLMNPQRSTUVWXYZ")

    public static func normalize(_ raw: String) throws -> String {
        let cleaned = raw
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "-", with: "")
            .replacingOccurrences(of: " ", with: "")
            .uppercased()
        guard cleaned.count == 8, cleaned.allSatisfy({ alphabet.contains($0) }) else {
            throw RelayError.invalidRemoteCode
        }
        return cleaned
    }

    public static func format(_ raw: String) -> String {
        let cleaned = raw
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "-", with: "")
            .replacingOccurrences(of: " ", with: "")
            .uppercased()
        guard cleaned.count == 8 else { return raw }
        let idx = cleaned.index(cleaned.startIndex, offsetBy: 4)
        return "\(cleaned[..<idx])-\(cleaned[idx...])"
    }
}

public struct RelayHostRegisterRequest: Codable, Sendable {
    public let hostID: String
    public let name: String
    public let platform: String
    public let protocolVersion: Int
    public let minimumProtocolVersion: Int

    enum CodingKeys: String, CodingKey {
        case hostID = "host_id"
        case name, platform
        case protocolVersion = "protocol_version"
        case minimumProtocolVersion = "minimum_protocol_version"
    }

    public init(hostID: String, name: String, platform: String) {
        self.hostID = hostID.uppercased()
        self.name = name
        self.platform = platform
        self.protocolVersion = YingchuiService.protocolVersion
        self.minimumProtocolVersion = WireProtocolCompatibility.minimumSupportedVersion
    }
}

public struct RelayHostRegisterResponse: Codable, Sendable {
    public let hostID: String
    public let hostSecret: String?
    public let remoteCode: String
    public let name: String
    public let platform: String
    public let protocolVersion: Int
    public let minimumProtocolVersion: Int
    public let wsPath: String

    enum CodingKeys: String, CodingKey {
        case hostID = "host_id"
        case hostSecret = "host_secret"
        case remoteCode = "remote_code"
        case name, platform
        case protocolVersion = "protocol_version"
        case minimumProtocolVersion = "minimum_protocol_version"
        case wsPath = "ws_path"
    }
}

public struct RelayHostRotateCodeRequest: Codable, Sendable {
    public let hostID: String
    enum CodingKeys: String, CodingKey { case hostID = "host_id" }
    public init(hostID: String) { self.hostID = hostID.uppercased() }
}

public struct RelayHostRotateCodeResponse: Codable, Sendable {
    public let hostID: String
    public let remoteCode: String
    enum CodingKeys: String, CodingKey {
        case hostID = "host_id"
        case remoteCode = "remote_code"
    }
}

public struct RelayHostResolveResponse: Codable, Sendable {
    public let online: Bool
    public let hostID: String?
    public let name: String?
    public let platform: String?
    public let protocolVersion: Int?
    public let minimumProtocolVersion: Int?

    enum CodingKeys: String, CodingKey {
        case online
        case hostID = "host_id"
        case name, platform
        case protocolVersion = "protocol_version"
        case minimumProtocolVersion = "minimum_protocol_version"
    }
}

public struct RelaySessionCreateRequest: Codable, Sendable {
    public let hostID: String?
    public let remoteCode: String?
    public let clientID: String

    enum CodingKeys: String, CodingKey {
        case hostID = "host_id"
        case remoteCode = "remote_code"
        case clientID = "client_id"
    }

    public init(hostID: String? = nil, remoteCode: String? = nil, clientID: String) {
        self.hostID = hostID?.uppercased()
        self.remoteCode = remoteCode
        self.clientID = clientID
    }
}

public struct RelaySessionCreateResponse: Codable, Sendable {
    public let sessionID: String
    public let clientToken: String
    public let hostID: String
    public let name: String
    public let platform: String
    public let protocolVersion: Int
    public let minimumProtocolVersion: Int
    public let wsPath: String

    enum CodingKeys: String, CodingKey {
        case sessionID = "session_id"
        case clientToken = "client_token"
        case hostID = "host_id"
        case name, platform
        case protocolVersion = "protocol_version"
        case minimumProtocolVersion = "minimum_protocol_version"
        case wsPath = "ws_path"
    }
}

public struct RelayHostControlMessage: Codable, Sendable {
    public let type: String
    public let sessionID: String?
    public let clientID: String?

    enum CodingKeys: String, CodingKey {
        case type
        case sessionID = "session_id"
        case clientID = "client_id"
    }

    public init(type: String, sessionID: String? = nil, clientID: String? = nil) {
        self.type = type
        self.sessionID = sessionID
        self.clientID = clientID
    }
}

private struct RelayServerErrorBody: Decodable {
    struct Detail: Decodable {
        let code: String?
        let message: String?
    }
    let error: Detail?
}

public enum RelayHTTPClient {
    public static let session: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 12
        config.timeoutIntervalForResource = 20
        config.waitsForConnectivity = false
        return URLSession(configuration: config)
    }()

    /// 长连接 WebSocket 必须使用独立会话，避免短请求 timeoutIntervalForResource=20 在 20 秒后强杀实时隧道。
    public static let webSocketSession: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 60
        config.timeoutIntervalForResource = 60 * 60 * 24 * 7
        config.waitsForConnectivity = false
        return URLSession(configuration: config)
    }()

    public static func post<Req: Encodable, Res: Decodable>(
        baseURL: URL,
        path: String,
        body: Req,
        bearerToken: String? = nil,
        responseType: Res.Type
    ) async throws -> Res {
        guard let url = URL(string: path, relativeTo: baseURL) else {
            throw RelayError.invalidConfiguration("中继接口地址无效")
        }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let bearerToken, !bearerToken.isEmpty {
            request.setValue("Bearer \(bearerToken)", forHTTPHeaderField: "Authorization")
        }
        request.httpBody = try JSONEncoder().encode(body)
        return try await execute(request, responseType: responseType)
    }

    public static func get<Res: Decodable>(
        baseURL: URL,
        path: String,
        queryItems: [URLQueryItem],
        responseType: Res.Type
    ) async throws -> Res {
        guard var components = URLComponents(url: baseURL, resolvingAgainstBaseURL: false) else {
            throw RelayError.invalidConfiguration("中继接口地址无效")
        }
        components.path = path
        components.queryItems = queryItems
        guard let url = components.url else {
            throw RelayError.invalidConfiguration("中继接口地址无效")
        }
        var request = URLRequest(url: url)
        request.httpMethod = "GET"
        return try await execute(request, responseType: responseType)
    }

    private static func execute<Res: Decodable>(_ request: URLRequest, responseType: Res.Type) async throws -> Res {
        let data: Data
        let response: URLResponse
        do {
            (data, response) = try await session.data(for: request)
        } catch {
            throw RelayError.networkError("中继服务器连接失败：\(error.localizedDescription)")
        }
        guard let http = response as? HTTPURLResponse else {
            throw RelayError.networkError("中继服务器响应无效")
        }
        guard (200...299).contains(http.statusCode) else {
            if let errBody = try? JSONDecoder().decode(RelayServerErrorBody.self, from: data),
               let msg = errBody.error?.message, !msg.isEmpty {
                if errBody.error?.code == "HOST_OFFLINE" {
                    throw RelayError.hostOffline
                }
                throw RelayError.serverError(msg)
            }
            throw RelayError.serverError("中继服务器返回状态 \(http.statusCode)")
        }
        do {
            return try JSONDecoder().decode(Res.self, from: data)
        } catch {
            throw RelayError.serverError("解析中继服务器响应失败")
        }
    }
}
