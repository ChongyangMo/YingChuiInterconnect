import CoreGraphics
import YingchuiProtocol

/// 单指滑动入口，在本地辨别左边缘右滑，避免先滚动页面再唤出应用栏。
@MainActor
final class DirectTouchFingerPan {
    private let interaction: DirectTouchInteraction
    private var start: CGPoint?
    private var edge: DirectTouchEdgeGesture?
    private var previousTranslation = CGPoint.zero
    private var scrolling = false
    private let diagnostics = DiagnosticEventLog(subsystem: "com.yingchui.interconnect.pad", category: "触摸手势", capacity: 30)

    init(interaction: DirectTouchInteraction) { self.interaction = interaction }

    func tap(at location: CGPoint, isFinger: Bool, braking: Bool) {
        if interaction.allowsLeftEdgeReveal, isFinger, DirectTouchEdgeGesture.containsTap(location, size: interaction.size, aspectRatio: interaction.aspectRatio) {
            diagnostics.record("左边缘点按命中：落点 \(location.x),\(location.y)")
            interaction.revealLeftEdge(at: location)
        } else if !braking {
            interaction.tap(at: location)
        }
    }

    func begin(at location: CGPoint, translation: CGPoint) {
        cancel()
        start = location
        edge = DirectTouchEdgeGesture(start: location, size: interaction.size, aspectRatio: interaction.aspectRatio,
                                      enabled: interaction.allowsLeftEdgeReveal)
        diagnostics.record("单指手势开始：画布 \(interaction.size.width)×\(interaction.size.height)，落点 \(location.x),\(location.y)，左边缘候选 \(edge?.decision == .pending)")
        update(translation: translation)
    }

    func update(translation: CGPoint) {
        guard let start, let decision = edge?.update(translation: translation) else { return }
        switch decision {
        case .pending: return
        case .revealed:
            diagnostics.record("左边缘右滑命中：累计位移 \(translation.x),\(translation.y)")
            interaction.revealLeftEdge(at: start)
            reset()
        case .scrolling:
            moveScroll(translation: translation, start: start)
        }
    }

    func end(translation: CGPoint, velocity: CGPoint, allowsMomentum: Bool) {
        guard let start else { return }
        update(translation: translation)
        // 短距离或斜向手势没有达到唤出条件时，保留原有页面滚动。
        if self.start != nil, !scrolling { moveScroll(translation: translation, start: start) }
        if scrolling { interaction.fingerScroll.end(velocity: velocity, allowsMomentum: allowsMomentum) }
        reset()
    }

    func cancel() {
        interaction.cancelFingerScroll()
        reset()
    }

    private func moveScroll(translation: CGPoint, start: CGPoint) {
        if !scrolling {
            diagnostics.record("单指页面滚动：首次位移 \(translation.x),\(translation.y)")
            interaction.beginFingerScroll(at: start)
            scrolling = interaction.fingerScroll.isActive
        }
        interaction.moveFingerScroll(by: CGPoint(x: translation.x - previousTranslation.x,
                                                y: translation.y - previousTranslation.y))
        previousTranslation = translation
    }

    private func reset() {
        start = nil
        edge = nil
        previousTranslation = .zero
        scrolling = false
    }
}
