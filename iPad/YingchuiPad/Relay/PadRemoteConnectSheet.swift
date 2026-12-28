import SwiftUI
import YingchuiProtocol

struct PadRemoteConnectSheet: View {
    @ObservedObject var model: PadConnectionModel
    @Environment(\.dismiss) private var dismiss
    let onConnected: () -> Void

    @State private var codeInput = ""
    @State private var isConnecting = false
    @State private var errorMessage: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("XXXX-XXXX", text: $codeInput)
                        .font(.system(.title3, design: .monospaced).weight(.semibold))
                        .textInputAutocapitalization(.characters)
                        .autocorrectionDisabled()
                        .submitLabel(.go)
                        .onSubmit { submit() }
                }

                if let errorMessage {
                    Section {
                        Text(errorMessage)
                            .foregroundStyle(.red)
                    }
                }

                Section {
                    Button {
                        submit()
                    } label: {
                        HStack {
                            Spacer()
                            if isConnecting {
                                ProgressView()
                            } else {
                                Text("连接")
                                    .fontWeight(.semibold)
                            }
                            Spacer()
                        }
                    }
                    .disabled(isConnecting || codeInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
            }
            .navigationTitle("远程连接")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消") { dismiss() }
                        .disabled(isConnecting)
                }
            }
        }
        .presentationDetents([.medium])
    }

    private func submit() {
        guard !isConnecting else { return }
        errorMessage = nil
        isConnecting = true
        let input = codeInput
        Task {
            do {
                try await model.connectViaRemoteCode(input)
                isConnecting = false
                onConnected()
                dismiss()
            } catch {
                isConnecting = false
                errorMessage = error.localizedDescription
            }
        }
    }
}
