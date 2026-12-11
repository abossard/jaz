import * as assert from "node:assert/strict";
import {
  selectLanguageModel,
  type LanguageModelSelector
} from "../../host/languageModelSelection.js";

interface FakeModel {
  readonly id: string;
}

class FakeNotFoundError extends Error {
  public readonly code = "NotFound";
}

describe("language model selection", () => {
  const notFound = (message: string): Error => new FakeNotFoundError(message);

  for (const requestedModel of ["missing-model", " MISSING-MODEL "]) {
    it(`rejects unavailable explicit model '${requestedModel}' without fallback`, async () => {
      const selections: LanguageModelSelector[] = [];
      await assert.rejects(
        selectLanguageModel<FakeModel>(
          requestedModel,
          async (selector) => {
            selections.push(selector ?? {});
            return [];
          },
          notFound
        ),
        (error: unknown) => {
          assert.ok(error instanceof FakeNotFoundError);
          assert.equal(
            error.message,
            `Model '${requestedModel.trim()}' is not available in VS Code Language Models.`
          );
          return true;
        }
      );
      assert.deepEqual(selections, [
        { id: requestedModel.trim() },
        { family: requestedModel.trim() }
      ]);
    });
  }

  for (const requestedModel of [undefined, "", "auto", " AUTO "]) {
    it(`selects an available Copilot model for '${requestedModel ?? ""}'`, async () => {
      const copilot: FakeModel = { id: "copilot-model" };
      const selections: Array<LanguageModelSelector | undefined> = [];
      const selected = await selectLanguageModel<FakeModel>(
        requestedModel,
        async (selector) => {
          selections.push(selector);
          return selector?.vendor === "copilot" ? [copilot] : [];
        },
        notFound
      );

      assert.equal(selected, copilot);
      assert.deepEqual(selections, [{ vendor: "copilot" }]);
    });
  }
});
