# Test lists for simple web projects

A test list says what a person would do on a page and what they should then see. It is plain data. CodingAssistant's own code carries it out in a browser inside Docker, so neither a model nor the project decides whether a test passes.

Only hand-written samples can be run today. Generated projects stay refused by the [execution gate](../EXECUTION_PROMOTION_REQUIREMENTS.md) and by the list of allowed versions below.

## In CodingAssistant

On the Quality & Delivery page, open "Try the page in Docker".

1. **Ask QA for a test list.** The local QA model turns the approved requirements into steps. CodingAssistant checks every step against the rules on this page and asks again when one does not fit.
2. **Approve the tests.** You can leave tests out and correct names and texts. The approval belongs to exactly these steps. A test you changed is saved as your own.
3. **Run this version once in Docker.** The approval of a run belongs to one saved version of the code. It shows its progress and can be stopped. Nothing starts again by itself after a restart.

The saved result goes to the QA review and to the repair of exactly that version, marked as observed facts. A pass is saved as `CHECKS_PASSED_NOT_VERIFIED` and does not make a project "Done".

## What may run

`tools/m4/simple_web_allowed_versions.json` names every version of code that may run, by its exact fingerprint. It holds the hand-written samples, and its `generated` part is empty. CodingAssistant has this list built in, and the script that starts the container reads it again. Allowing a generated version needs the owner's explicit yes and its own pull request.

A run is also refused until the [safety checks](DOCKER_SAFETY_CHECKS.md) have passed with the Docker, Node.js and check files that are installed now.

## An example

```json
{
  "contract": "simple-web-steps-v1",
  "tests": [
    {
      "id": "tip-on-100",
      "title": "A bill of 100 with a 15% tip is 115",
      "source": { "kind": "requirement", "reference": "The page adds the tip to the bill" },
      "steps": [
        { "action": "type", "field": "Bill", "text": "100" },
        { "action": "click", "name": "Calculate" },
        { "action": "expect-near", "near": "Total", "text": "115.00" }
      ]
    }
  ]
}
```

`source.kind` is `requirement`, `owner`, `bug-report` or `existing-project`. The last two are for later work on existing projects.

## Steps

| Action | Values | What happens |
| --- | --- | --- |
| `open` | `page` | Opens another page of the project |
| `type` | `field`, `text` | Replaces the text in an input box |
| `choose` | `field`, `option` | Picks an option from a list |
| `tick`, `untick` | `field` | Sets a checkbox, or picks a radio button |
| `click` | `name` | Clicks one button or link |
| `press` | `key` | Presses Enter, Escape, Tab, Backspace, Delete or an arrow key |
| `reload` | | Loads the page again |
| `restart` | | Closes the browser and opens the project again, once per test |
| `expect` | `text` | The text is visible somewhere on the page |
| `expect-near` | `near`, `text` | The text is visible in the same row or block as a label |
| `expect-missing` | `text` | The text is not visible |
| `expect-field` | `field`, `text` | An input box holds exactly this text |

Fields and buttons are found by the name a person sees, such as a label. Each name must fit exactly one field or button. A number must match completely: `15.00` does not match `115.00`. Messages that a page shows with `alert` or `confirm` are answered with OK, and `expect` can read them until the next action. Every test ends with an `expect` step and gets a new, empty browser.

## Limits

- 20 tests of 30 steps. 12 files of `.html`, `.css`, `.js` or `.json`, 64 KB each and 160,000 bytes together.
- Hidden, transparent, tiny and off-screen text does not count. Text in the background colour does count, so this cheat is not caught.
- A page that always shows one fixed answer is only caught when the list asks for more than one answer.
- A passing list shows that these steps work. It does not show that the project has no other mistakes.

## The files

`tools/m4/simple_web_*.mjs`: `test_list` defines the format, `page_check` looks for missing files and spelling mistakes in code, `driver` uses the page, `test_runner` carries out the list, and `container` runs all of it in Docker with the settings that were already approved. CodingAssistant starts `simple_web_project.mjs` and sends it the project as text, so no project file is written to or run on the computer itself. `receipt` remembers the last passed safety check. `windows_simple_web_qualification.mjs --run` runs the samples and is part of [the safety checks](DOCKER_SAFETY_CHECKS.md).
