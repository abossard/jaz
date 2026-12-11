import * as vscode from "vscode";

interface SerializedCell {
  readonly kind: "code" | "markup";
  readonly languageId: string;
  readonly value: string;
}

interface SerializedNotebook {
  readonly version: number;
  readonly cells: readonly SerializedCell[];
}

export class JazNotebookSerializer implements vscode.NotebookSerializer {
  public deserializeNotebook(
    content: Uint8Array,
    _token: vscode.CancellationToken
  ): vscode.NotebookData {
    const raw = Buffer.from(content).toString("utf8").trim();
    if (raw.length === 0) {
      return new vscode.NotebookData([]);
    }

    try {
      const parsed = JSON.parse(raw) as Partial<SerializedNotebook>;
      const cells = Array.isArray(parsed.cells)
        ? parsed.cells.map(
            (cell) =>
              new vscode.NotebookCellData(
                cell.kind === "markup"
                  ? vscode.NotebookCellKind.Markup
                  : vscode.NotebookCellKind.Code,
                typeof cell.value === "string" ? cell.value : "",
                typeof cell.languageId === "string" ? cell.languageId : "csharp"
              )
          )
        : [];
      return new vscode.NotebookData(cells);
    } catch {
      return new vscode.NotebookData([
        new vscode.NotebookCellData(vscode.NotebookCellKind.Code, raw, "csharp")
      ]);
    }
  }

  public serializeNotebook(
    data: vscode.NotebookData,
    _token: vscode.CancellationToken
  ): Uint8Array {
    const payload: SerializedNotebook = {
      version: 1,
      cells: data.cells.map((cell) => ({
        kind: cell.kind === vscode.NotebookCellKind.Markup ? "markup" : "code",
        languageId: cell.languageId,
        value: cell.value
      }))
    };
    return Buffer.from(JSON.stringify(payload, null, 2) + "\n", "utf8");
  }
}
