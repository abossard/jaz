import * as assert from "node:assert/strict";
import { unwrapCodeFence } from "../../host/unwrapCodeFence.js";

describe("unwrapCodeFence", () => {
  const wrappedCases: readonly [string, string, string][] = [
    ["csharp", "```csharp\nreturn 42;\n```", "return 42;"],
    ["cs", "```cs\nreturn 42;\n```", "return 42;"],
    ["empty", "```\nreturn 42;\n```", "return 42;"],
    [
      "trimmed",
      "  \n```csharp\r\nvar answer = 42;\r\n```\n  ",
      "var answer = 42;"
    ],
    [
      "indented",
      "  ```csharp\nreturn 42;\n```",
      "return 42;"
    ],
    [
      "4-backtick outer fence",
      "````csharp\nreturn 42;\n````",
      "return 42;"
    ],
    [
      "4-backtick wrapping inner 3-backtick fence",
      "````csharp\nvar md = \"```mermaid\\nA --> B\\n```\";\nreturn md;\n````",
      "var md = \"```mermaid\\nA --> B\\n```\";\nreturn md;"
    ]
  ];

  for (const [name, input, expected] of wrappedCases) {
    it(`unwraps a complete outer ${name} fence`, () => {
      assert.equal(unwrapCodeFence(input), expected);
    });
  }

  const identityCases: readonly [string, string][] = [
    [
      "inner mermaid fence",
      "var graph = \"```mermaid\\nflowchart TD\\n```\";\\nreturn graph;"
    ],
    ["opening fence only", "```csharp\nreturn 42;"],
    ["closing fence only", "return 42;\n```"],
    ["trailing prose", "```csharp\nreturn 42;\n```\nMore text"],
    ["leading prose", "Text\n```csharp\nreturn 42;\n```"],
    [
      "two separate fenced blocks with prose between them",
      "```csharp\nvar a = 1;\n```\nNow compute the result:\n```csharp\nreturn a + 1;\n```"
    ],
    [
      "two separate fenced blocks separated by blank line",
      "```csharp\nvar a = 1;\n```\n\n```csharp\nreturn a + 1;\n```"
    ]
  ];

  for (const [name, input] of identityCases) {
    it(`preserves ${name}`, () => {
      assert.equal(unwrapCodeFence(input), input);
    });
  }
});
