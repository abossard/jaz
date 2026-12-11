export interface LanguageModelSelector {
  readonly id?: string;
  readonly family?: string;
  readonly vendor?: string;
}

export async function selectLanguageModel<T>(
  requestedModel: string | undefined,
  selectModels: (
    selector?: LanguageModelSelector
  ) => PromiseLike<readonly T[]>,
  createNotFound: (message: string) => Error
): Promise<T> {
  const desired = requestedModel?.trim();
  const isExplicit = desired && desired.toLowerCase() !== "auto";
  if (isExplicit) {
    const byId = await selectModels({ id: desired });
    if (byId.length > 0) {
      return byId[0]!;
    }

    const byFamily = await selectModels({ family: desired });
    if (byFamily.length > 0) {
      return byFamily[0]!;
    }

    throw createNotFound(
      `Model '${desired}' is not available in VS Code Language Models.`
    );
  }

  const copilotModels = await selectModels({ vendor: "copilot" });
  if (copilotModels.length > 0) {
    return copilotModels[0]!;
  }

  const anyModels = await selectModels();
  if (anyModels.length > 0) {
    return anyModels[0]!;
  }

  throw createNotFound(
    "No VS Code Language Model is available. Sign in to GitHub Copilot or switch JAZ backend via 'JAZ: Select Backend / Model'."
  );
}
