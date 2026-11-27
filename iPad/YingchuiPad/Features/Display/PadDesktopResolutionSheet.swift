import SwiftUI
import YingchuiProtocol

struct PadDesktopResolutionSheet: View {
    @ObservedObject var model: PadConnectionModel
    @Environment(\.dismiss) private var dismiss
    @State private var width = ""
    @State private var height = ""
    @State private var error: String?
    private let presets = [StreamDimensions(width: 1920, height: 1080), StreamDimensions(width: 2560, height: 1440),
                           StreamDimensions(width: 3840, height: 2160)]

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    choice("自动适配 iPad", size: nil)
                    ForEach(presets, id: \.width) { size in choice("\(size.width)×\(size.height)", size: size) }
                }
                Section {
                    HStack {
                        TextField("宽", text: $width).accessibilityLabel("自定义宽度")
                        Text("×").foregroundStyle(.secondary)
                        TextField("高", text: $height).accessibilityLabel("自定义高度")
                    }.keyboardType(.numberPad)
                    Button("应用自定义分辨率") {
                        guard let w = Int(width), let h = Int(height) else { error = "请输入整数宽度和高度"; return }
                        apply(StreamDimensions(width: w, height: h))
                    }.disabled(width.isEmpty || height.isEmpty || !model.isPaired)
                }
                if let error { Text(error).foregroundStyle(.red).accessibilityLabel("错误：" + error) }
            }
            .navigationTitle("分辨率").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("完成") { dismiss() } } }
            .onAppear {
                if let size = model.selectedDesktopResolution { width = String(size.width); height = String(size.height) }
            }
        }
        .presentationDetents([.medium, .large])
    }
    private func choice(_ title: String, size: StreamDimensions?) -> some View {
        Button { apply(size) } label: {
            HStack {
                Text(title).foregroundStyle(.primary)
                Spacer()
                if model.selectedDesktopResolution == size { Image(systemName: "checkmark").accessibilityHidden(true) }
            }
        }.disabled(!model.isPaired)
            .accessibilityAddTraits(model.selectedDesktopResolution == size ? .isSelected : [])
    }
    private func apply(_ size: StreamDimensions?) {
        error = model.selectDesktopResolution(size)
        if error == nil { dismiss() }
    }
}
