import AVFoundation
import Combine
import CoreGraphics
import SwiftUI

enum PadPinchPhase {
    case began, changed, ended
}

/// 管理全屏双指缩放与鼠标靠近边缘时的自动平移，不触发视频重建。
@MainActor
final class PadFullScreenZoomState: ObservableObject {
    static let minScale: CGFloat = 1.0
    static let maxScale: CGFloat = 4.0

    @Published private(set) var scale: CGFloat = 1.0
    @Published private(set) var offset: CGSize = .zero

    private(set) var viewportSize: CGSize = .zero
    private(set) var contentAspectRatio: CGFloat?

    private var pinchStartScale: CGFloat = 1.0
    private var pinchStartOffset: CGSize = .zero
    private var pinchStartAnchor: CGPoint = .zero

    var isZoomed: Bool { scale > 1.01 }

    var zoomBadgeText: String {
        String(format: "%.1f×", scale)
    }

    func updateLayout(viewportSize: CGSize, aspectRatio: Double?) {
        self.viewportSize = viewportSize
        if let aspectRatio, aspectRatio.isFinite, aspectRatio > 0.1 {
            self.contentAspectRatio = CGFloat(aspectRatio)
        }
        offset = clampedOffset(offset, scale: scale)
    }

    func reset(animated: Bool = true) {
        let apply = {
            self.scale = Self.minScale
            self.offset = .zero
        }
        if animated {
            withAnimation(.easeOut(duration: 0.2)) { apply() }
        } else {
            apply()
        }
    }

    func handlePinch(phase: PadPinchPhase, scaleFactor: CGFloat, anchor: CGPoint) {
        guard viewportSize.width > 1, viewportSize.height > 1 else { return }
        switch phase {
        case .began:
            pinchStartScale = scale
            pinchStartOffset = offset
            pinchStartAnchor = anchor
        case .changed:
            let proposedScale = min(Self.maxScale, max(Self.minScale, pinchStartScale * scaleFactor))
            let center = CGPoint(x: viewportSize.width * 0.5, y: viewportSize.height * 0.5)
            let ratio = proposedScale / max(0.001, pinchStartScale)
            // 保持双指中心对应的内容点跟随当前手指位置，实现自然锚点缩放。
            let anchorFromCenter = CGPoint(x: pinchStartAnchor.x - center.x, y: pinchStartAnchor.y - center.y)
            let panDelta = CGPoint(x: anchor.x - pinchStartAnchor.x, y: anchor.y - pinchStartAnchor.y)
            let nextX = pinchStartOffset.width * ratio + anchorFromCenter.x * (1 - ratio) + panDelta.x
            let nextY = pinchStartOffset.height * ratio + anchorFromCenter.y * (1 - ratio) + panDelta.y
            scale = proposedScale
            offset = clampedOffset(CGSize(width: nextX, height: nextY), scale: proposedScale)
        case .ended:
            if scale <= 1.04 {
                reset(animated: true)
            } else {
                offset = clampedOffset(offset, scale: scale)
            }
        }
    }

    /// 放大状态下，当鼠标光标移动到画面边缘安全区外时自动平移画面以跟随光标。
    func autoPanForCursor(normalizedX: CGFloat, normalizedY: CGFloat) {
        guard isZoomed, viewportSize.width > 1, viewportSize.height > 1 else { return }
        let baseRect = baseContentRect()
        guard baseRect.width > 1, baseRect.height > 1 else { return }

        let clampedNX = min(1, max(0, normalizedX))
        let clampedNY = min(1, max(0, normalizedY))
        let basePoint = CGPoint(
            x: baseRect.minX + clampedNX * baseRect.width,
            y: baseRect.minY + clampedNY * baseRect.height
        )
        let screenPoint = viewportPoint(fromBasePoint: basePoint)
        let marginX = min(72, viewportSize.width * 0.14)
        let marginY = min(72, viewportSize.height * 0.14)

        var dx: CGFloat = 0
        var dy: CGFloat = 0
        if screenPoint.x < marginX {
            dx = marginX - screenPoint.x
        } else if screenPoint.x > viewportSize.width - marginX {
            dx = (viewportSize.width - marginX) - screenPoint.x
        }
        if screenPoint.y < marginY {
            dy = marginY - screenPoint.y
        } else if screenPoint.y > viewportSize.height - marginY {
            dy = (viewportSize.height - marginY) - screenPoint.y
        }
        guard abs(dx) > 0.1 || abs(dy) > 0.1 else { return }

        let target = clampedOffset(CGSize(width: offset.width + dx, height: offset.height + dy), scale: scale)
        if abs(target.width - offset.width) > 0.1 || abs(target.height - offset.height) > 0.1 {
            offset = target
        }
    }

    /// 将触摸坐标从当前缩放平移后的视口反算回未缩放视口坐标。
    func basePoint(fromViewportPoint point: CGPoint) -> CGPoint {
        guard isZoomed, viewportSize.width > 1, viewportSize.height > 1 else { return point }
        let center = CGPoint(x: viewportSize.width * 0.5, y: viewportSize.height * 0.5)
        return CGPoint(
            x: (point.x - center.x - offset.width) / scale + center.x,
            y: (point.y - center.y - offset.height) / scale + center.y
        )
    }

    /// 当前 1 pt 手指滑动对应的远程桌面视觉像素倍率（放大时自动提高精细度）。
    func pointerScaleFactor(captureWidth: Double?) -> Double {
        let baseWidth = baseContentRect().width
        guard let captureWidth, captureWidth > 1, baseWidth > 1 else {
            return 1.35 / Double(max(1.0, scale))
        }
        // 让手指在 iPad 屏幕上移动的距离与远程光标的视觉位移近似 1:1，放大后自动等比减速便于精准点击。
        let visualRatio = captureWidth / Double(baseWidth)
        return max(0.35, min(3.5, visualRatio / Double(max(1.0, scale))))
    }

    private func viewportPoint(fromBasePoint point: CGPoint) -> CGPoint {
        let center = CGPoint(x: viewportSize.width * 0.5, y: viewportSize.height * 0.5)
        return CGPoint(
            x: (point.x - center.x) * scale + center.x + offset.width,
            y: (point.y - center.y) * scale + center.y + offset.height
        )
    }

    private func baseContentRect() -> CGRect {
        let bounds = CGRect(origin: .zero, size: viewportSize)
        guard let ratio = contentAspectRatio, ratio > 0.1 else { return bounds }
        return AVMakeRect(aspectRatio: CGSize(width: ratio, height: 1), insideRect: bounds)
    }

    private func clampedOffset(_ proposed: CGSize, scale: CGFloat) -> CGSize {
        guard scale > 1.001, viewportSize.width > 1, viewportSize.height > 1 else { return .zero }
        let baseRect = baseContentRect()
        let scaledWidth = baseRect.width * scale
        let scaledHeight = baseRect.height * scale
        let maxOffsetX = max(0, (scaledWidth - viewportSize.width) * 0.5)
        let maxOffsetY = max(0, (scaledHeight - viewportSize.height) * 0.5)
        return CGSize(
            width: min(maxOffsetX, max(-maxOffsetX, proposed.width)),
            height: min(maxOffsetY, max(-maxOffsetY, proposed.height))
        )
    }
}
