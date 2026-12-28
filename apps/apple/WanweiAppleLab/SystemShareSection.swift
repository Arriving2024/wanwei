import Foundation
import SwiftUI
import UIKit
import UniformTypeIdentifiers

/// Keep the selected document's security scope open until UIKit dismisses its share sheet.
/// No file is imported into a library, put on the clipboard, or added to the capability report.
private final class SharedDocument: Identifiable {
    let id = UUID()
    let url: URL
    private let scoped: Bool

    init?(_ source: URL) {
        guard source.isFileURL else { return nil }
        let opened = source.startAccessingSecurityScopedResource()
        guard (try? source.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true else {
            if opened { source.stopAccessingSecurityScopedResource() }
            return nil
        }
        self.url = source
        self.scoped = opened
    }

    deinit {
        if scoped { url.stopAccessingSecurityScopedResource() }
    }
}

private struct SystemShareSheet: UIViewControllerRepresentable {
    let document: SharedDocument
    let finished: (Bool, Bool) -> Void

    func makeUIViewController(context: Context) -> UIActivityViewController {
        let controller = UIActivityViewController(
            activityItems: [document.url],
            applicationActivities: nil
        )
        controller.completionWithItemsHandler = { _, completed, _, error in
            let failed = error != nil
            DispatchQueue.main.async { finished(completed, failed) }
        }
        return controller
    }

    func updateUIViewController(_ controller: UIActivityViewController, context: Context) {}
}

@MainActor
struct SystemShareSection: View {
    @State private var selecting = false
    @State private var document: SharedDocument?
    @State private var status = ""

    var body: some View {
        Section {
            Button {
                status = ""
                selecting = true
            } label: {
                Label("选择文件并打开系统分享", systemImage: "square.and.arrow.up")
            }
            .accessibilityIdentifier("system_share_file")
            .fileImporter(
                isPresented: $selecting,
                allowedContentTypes: [.data],
                allowsMultipleSelection: false
            ) { result in
                switch result {
                case .success(let files):
                    guard let file = files.first, let item = SharedDocument(file) else {
                        status = "无法读取这份文件。请先在「文件」中下载，再重新选择。"
                        return
                    }
                    document = item
                case .failure:
                    status = "选择未完成，可以重新选择。"
                }
            }
            .sheet(item: $document) { selected in
                SystemShareSheet(document: selected) { completed, failed in
                    if failed {
                        status = "系统分享未完成，请检查原文件和接收端。"
                    } else {
                        status = completed ? "已交给系统分享，请在对方设备确认收到。" : "已取消系统分享。"
                    }
                    document = nil
                }
            }
            if !status.isEmpty {
                Text(status).font(.footnote).foregroundStyle(.secondary)
            }
        } header: {
            Text("附近收发")
        } footer: {
            Text("若系统列出了接收方，可选择隔空投送。附近设备列表和实际传输由系统管理。")
        }
    }
}
