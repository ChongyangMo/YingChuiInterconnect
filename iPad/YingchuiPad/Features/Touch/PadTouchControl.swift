import SwiftUI
import YingchuiProtocol

enum PadControlMode: String, CaseIterable, Identifiable {
    case mouseKeyboard, touch
    var id: String { rawValue }
    var title: String { self == .touch ? "触摸" : "鼠标键盘" }
    static let preferenceKey = "YingchuiControlMode"
}

struct PadControlModePicker: View {
    var showsHelp = false
    @AppStorage(PadControlMode.preferenceKey) private var mode: PadControlMode = .mouseKeyboard
    var body: some View {
        HStack(spacing: 12) {
            if showsHelp {
                PadSettingsHelpLabel(topic: .controlMode)
                Spacer(minLength: 0)
            }
            Picker("操作方式", selection: $mode) {
                ForEach(PadControlMode.allCases) { Text($0.title).tag($0) }
            }
            .modifier(PadControlPickerLabel(hidden: showsHelp))
            .accessibilityIdentifier("control-mode-picker")
        }
    }
}

struct PadVideoInteractionSurface: View {
    @ObservedObject var model: PadConnectionModel
    var zoomState: PadFullScreenZoomState? = nil
    @AppStorage(PadControlMode.preferenceKey) private var mode: PadControlMode = .mouseKeyboard

    var body: some View {
        if mode == .touch {
            let streamID = model.activeStreamID
            DirectTouchSurface(
                aspectRatio: model.videoAspectRatio,
                streamID: streamID,
                enabled: model.isPaired && model.videoIsPlaying && !model.displayModeChanging && model.supportsDirectTouch,
                allowsLeftEdgeReveal: model.hostCapabilities.stageManager,
                pointTransform: zoomState.map { zoom in { zoom.basePoint(fromViewportPoint: $0) } },
                onPinch: zoomState.map { zoom in { zoom.handlePinch(phase: $0, scaleFactor: $1, anchor: $2) } }
            ) { touch in
                if let streamID { model.sendTouch(touch, streamID: streamID) }
            }
            .overlay {
                if model.isPaired && !model.supportsDirectTouch {
                    Text("请更新电脑端以使用触摸控制").font(.callout)
                        .padding().background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
                }
            }
        } else {
            RemoteGestureSurface(
                streamID: model.activeStreamID,
                enabled: model.isPaired && model.videoIsPlaying && !model.displayModeChanging,
                pointerScale: 1.0,
                onMove: { dx, dy in
                    let factor = zoomState?.pointerScaleFactor(captureWidth: model.videoRenderer.cursor.captureBounds?.width) ?? 1.25
                    model.sendPointerDelta(x: dx * factor, y: dy * factor) { nx, ny in
                        zoomState?.autoPanForCursor(normalizedX: nx, normalizedY: ny)
                    }
                },
                onTap: { model.sendMouseClick(button: .left) },
                onRightTap: { model.sendMouseClick(button: .right) },
                onScroll: { model.sendScroll(deltaX: $0, deltaY: $1) },
                onDragChanged: { model.sendMouseButton(button: .left, pressed: $0) },
                onPinch: zoomState.map { zoom in { zoom.handlePinch(phase: $0, scaleFactor: $1, anchor: $2) } }
            )
        }
    }
}

extension PadConnectionModel {
    @MainActor
    func sendTouch(_ touch: RemoteTouchInput, streamID: UUID) {
        guard isPaired, activeStreamID == streamID else { return }
        guard supportsDirectTouch else { statusText = "请更新电脑端以使用触摸控制"; return }
        guard touch.phase != .hover || supportsTouchHover else {
            statusText = "请更新电脑端以使用触摸悬停"
            return
        }
        do { try touch.validate() }
        catch { statusText = error.localizedDescription; return }
        videoRenderer.prepareForInteraction()
        let cursorInput = videoRenderer.cursor.touch(touch)
        let epoch = connectionEpoch.value
        networkQueue.async { [weak self] in
            guard let self, self.connectionEpoch.value == epoch, self.activeStreamID == streamID,
                  self.wantsStreaming, let connection = self.connection else { return }
            self.flushPointerDelta()
            self.sendControl(WireMessage(kind: .touchInput, streamID: streamID, touch: touch, cursorInput: cursorInput), over: connection)
        }
    }
}

private struct PadControlPickerLabel: ViewModifier {
    let hidden: Bool
    @ViewBuilder func body(content: Content) -> some View {
        if hidden { content.labelsHidden() } else { content }
    }
}
