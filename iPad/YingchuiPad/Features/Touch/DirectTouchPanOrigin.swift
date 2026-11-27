import CoreGraphics

/// 使用手指第一次接触的位置，不依赖识别器开始识别时的 translation 起点。
struct DirectTouchPanOrigin {
    private(set) var start: CGPoint?

    mutating func begin(at point: CGPoint) {
        clear()
        receive(at: point)
    }

    mutating func receive(at point: CGPoint) {
        guard start == nil, point.x.isFinite, point.y.isFinite else { return }
        start = point
    }

    func translation(to point: CGPoint) -> CGPoint? {
        guard let start, point.x.isFinite, point.y.isFinite else { return nil }
        return CGPoint(x: point.x - start.x, y: point.y - start.y)
    }

    mutating func clear() { start = nil }
}
