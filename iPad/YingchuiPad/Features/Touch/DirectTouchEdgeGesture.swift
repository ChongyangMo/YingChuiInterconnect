import CoreGraphics

/// 仅接管视频内容左侧的短距离右滑；其余方向尽早交还页面滚动。
struct DirectTouchEdgeGesture {
    enum Decision: Equatable { case pending, scrolling, revealed }
    private(set) var decision: Decision

    init(start: CGPoint, size: CGSize, aspectRatio: Double?, enabled: Bool = true) {
        decision = enabled && Self.contains(start, size: size, aspectRatio: aspectRatio) ? .pending : .scrolling
    }

    static func contains(_ point: CGPoint, size: CGSize, aspectRatio: Double?) -> Bool {
        guard let rect = DirectTouchGeometry.contentRect(in: size, aspectRatio: aspectRatio),
              point.x.isFinite, point.y.isFinite, rect.width >= 112, rect.height > 88 else { return false }
        return point.x >= rect.minX && point.x <= min(rect.maxX, rect.minX + 16)
            && point.y >= rect.minY + 44 && point.y <= rect.maxY - 44
    }

    /// 点按入口只占最边缘的中段，避开窗口按钮及浏览器工具栏。
    static func containsTap(_ point: CGPoint, size: CGSize, aspectRatio: Double?) -> Bool {
        guard contains(point, size: size, aspectRatio: aspectRatio),
              let rect = DirectTouchGeometry.contentRect(in: size, aspectRatio: aspectRatio) else { return false }
        return point.x <= rect.minX + 6
            && point.y >= rect.minY + rect.height * 0.25
            && point.y <= rect.minY + rect.height * 0.75
    }

    mutating func update(translation: CGPoint) -> Decision {
        guard decision == .pending else { return decision }
        guard translation.x.isFinite, translation.y.isFinite else { decision = .scrolling; return decision }
        let horizontal = translation.x
        let vertical = abs(translation.y)
        if horizontal <= -8 || (vertical >= 8 && vertical > horizontal) {
            decision = .scrolling
        } else if horizontal >= 20 && horizontal >= vertical * 1.5 {
            decision = .revealed
        } else if hypot(horizontal, vertical) >= 24 {
            decision = .scrolling
        }
        return decision
    }
}
