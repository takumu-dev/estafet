// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from "vitest";
import { App } from "./app.js";
import type { OpenedFactory } from "./editor-source.js";
import {
  exampleCheck,
  exampleFactory,
  exampleProducts,
  ExampleSource,
  exampleWash,
} from "./example-factory.js";

let source: ExampleSource;

beforeEach(() => {
  source = new ExampleSource();
  // jsdom has no layout. The plan shows 4 m x 7 m, so one pixel is 1 cm.
  vi.spyOn(Element.prototype, "getBoundingClientRect").mockReturnValue(new DOMRect(0, 0, 400, 700));
  Object.assign(Element.prototype, { setPointerCapture: () => undefined });
});
afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

function button(name: string | RegExp): HTMLButtonElement {
  return screen.getByRole<HTMLButtonElement>("button", { name });
}

function field(name: string | RegExp): HTMLInputElement {
  return screen.getByLabelText<HTMLInputElement>(name);
}

/** An object on the floor plan. */
function onPlan(name: string): HTMLElement {
  const plan = within(screen.getByRole("group", { name: "Floor plan" }));
  return plan.getByRole("button", { name: new RegExp(`^${name},`) });
}

function select(name: string): void {
  fireEvent.pointerDown(onPlan(name), { button: 0, pointerId: 1 });
  fireEvent.pointerUp(onPlan(name), { pointerId: 1 });
}

/** Moves an object with the mouse, in pixels to the right and down. */
function drag(name: string, right: number, down: number): void {
  const at = { button: 0, pointerId: 1 };
  fireEvent.pointerDown(onPlan(name), { ...at, clientX: 100, clientY: 100 });
  fireEvent.pointerMove(onPlan(name), { ...at, clientX: 100 + right, clientY: 100 + down });
  fireEvent.pointerUp(onPlan(name), at);
}

function write(input: HTMLElement, value: string): void {
  fireEvent.change(input, { target: { value } });
}

async function openStandard(): Promise<void> {
  render(<App source={source} />);
  await screen.findByText("No errors");
}

async function openCopy(): Promise<void> {
  await openStandard();
  saveCopy("mine");
  await screen.findByText("./start.sh one-part --factory mine");
}

function saveCopy(name: string): void {
  fireEvent.click(button("Make a copy"));
  write(field("Name of the copy"), name);
  fireEvent.click(button("Save the copy"));
}

/** Selects the option with a text. */
function choose(list: HTMLElement, text: string): void {
  write(list, within(list).getByRole<HTMLOptionElement>("option", { name: text }).value);
}

describe("the standard factory", () => {
  it("is visible, but nobody can change it", async () => {
    await openStandard();

    select("wash-1");

    expect(screen.getByRole("heading", { name: "Machine wash-1" })).toBeDefined();
    expect(field("Name").matches(":disabled")).toBe(true);
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull();
    expect(screen.queryByRole("button", { name: /Remove/ })).toBeNull();
    expect(screen.queryByRole("button", { name: "Add" })).toBeNull();

    drag("wash-1", 50, 0);
    fireEvent.keyDown(onPlan("wash-1"), { key: "ArrowLeft" });
    fireEvent.keyDown(onPlan("wash-1"), { key: "Delete" });

    expect(field(/^x/).value).toBe("0.7");
  });

  it("is the source of a copy with a correct name that is new", async () => {
    source.factories.set("other", source.factories.get("standard") ?? never());
    await openStandard();
    fireEvent.click(button("Make a copy"));

    write(field("Name of the copy"), "My Factory");
    expect(button("Save the copy").disabled).toBe(true);

    write(field("Name of the copy"), "other");
    fireEvent.click(button("Save the copy"));
    expect((await screen.findByRole("alert")).textContent).toContain(
      "The file other.yaml is a different one.",
    );

    write(field("Name of the copy"), "mine");
    fireEvent.click(button("Save the copy"));
    expect(await screen.findByText("./start.sh one-part --factory mine")).toBeDefined();
    expect(screen.getByLabelText<HTMLSelectElement>("Factory").value).toBe("mine");
    expect(source.factories.get("mine")).toEqual({
      ...source.factories.get("standard"),
      name: "mine",
    });
  });
});

function never(): never {
  throw new Error("It must be there.");
}

describe("a copy", () => {
  it("changes with the mouse, and is saved", async () => {
    await openCopy();
    expect(button("Save").disabled).toBe(true);

    // 0.103 m to the right and 0.2 m up. The new position is on the grid of 5 cm.
    drag("wash-1", 10.3, -20);

    expect([field(/^x/).value, field(/^y/).value]).toEqual(["0.8", "4.2"]);
    expect(screen.queryByText("./start.sh one-part --factory mine")).toBeNull();
    await waitFor(() => {
      expect(button("Save").disabled).toBe(false);
    });
    fireEvent.click(button("Save"));
    await screen.findByText("All changes are saved.");
    expect(source.factories.get("mine")?.areas["machining"]?.machines).toMatchObject([
      { name: "wash-1", position: [0.8, 4.2] },
    ]);
  });

  it("does not move with the right mouse button", async () => {
    await openCopy();
    fireEvent.pointerDown(onPlan("wash-1"), { button: 2, pointerId: 1 });
    expect(screen.queryByRole("heading", { name: "Machine wash-1" })).toBeNull();
  });

  it("does not change with a click", async () => {
    await openCopy();
    drag("wash-1", 2, 2);
    expect(field(/^x/).value).toBe("0.7");
    expect(screen.getByText("All changes are saved.")).toBeDefined();
  });

  it("shows an error at each object, and cannot be saved with it", async () => {
    await openCopy();
    select("wash-1");
    write(field(/^x/), "0");

    const text = "The objects arm-1 and wash-1 touch each other.";
    expect(await screen.findByRole("button", { name: new RegExp(text) })).toBeDefined();
    expect(onPlan("arm-1").getAttribute("aria-label")).toContain("1 error");
    expect(onPlan("wash-1").getAttribute("aria-label")).toContain("1 error");
    expect(onPlan("rack").getAttribute("aria-label")).not.toContain("error");
    expect(button("Save").disabled).toBe(true);

    // A click on the error selects its first object.
    select("rack");
    fireEvent.click(button(new RegExp(text)));
    expect(screen.getByRole("heading", { name: "Arm arm-1" })).toBeDefined();

    fireEvent.click(button("Undo"));
    expect(await screen.findByText("No errors")).toBeDefined();
  });

  it("shows the error of an area at its name", async () => {
    await openCopy();
    const errors = [{ text: "The area bay needs 3 docks.", paths: ["$.areas.bay"] }];
    const check = exampleCheck(exampleFactory);
    vi.spyOn(source, "checkFactory").mockResolvedValue({ ...check, errors });
    drag("wash-1", 10, 0);
    await screen.findByRole("button", { name: /The area bay needs 3 docks/ });
    expect(onPlan("bay").textContent).toBe("bay!");
    expect(onPlan("machining").textContent).toBe("machining");
  });

  it("does not select the area when the selected object goes away", async () => {
    await openCopy();
    write(field("Object"), "Dock");
    fireEvent.click(button("Add"));
    expect(screen.getByRole("heading", { name: /^Dock / })).toBeDefined();
    fireEvent.click(button("Undo"));
    expect(screen.queryByRole("heading", { name: /^(Dock|Area) / })).toBeNull();
  });

  it("can use a product with the simulated device of a different plugin", async () => {
    vi.spyOn(source, "readProducts").mockResolvedValue([
      ...exampleProducts,
      { ...exampleWash, plugin: "acme" },
    ]);
    await openCopy();
    const plugins = (): string[] =>
      (source.factories.get("mine")?.areas["machining"]?.machines ?? []).map((one) => one.plugin);
    const name = `${exampleWash.vendor} ${exampleWash.model}`;

    write(field("Object"), `Wash: ${name}, plugin acme`);
    fireEvent.click(button("Add"));
    await screen.findByText("No errors");
    fireEvent.click(button("Save"));
    await screen.findByText("All changes are saved.");
    expect(plugins()).toEqual([exampleWash.plugin, "acme"]);

    choose(field("Product"), `${name}, plugin ${exampleWash.plugin ?? ""} (wash)`);
    expect(screen.getByText(new RegExp(`^Plugin ${exampleWash.plugin ?? ""} `))).toBeDefined();
  });

  it.each([
    [() => Promise.resolve(), "Copied"],
    [() => Promise.reject(new Error("No permission.")), "Select the command, and copy it."],
  ])("gives a command that the user can copy", async (writeText, answer) => {
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    await openCopy();
    fireEvent.click(button("Copy"));
    expect(await screen.findByText(answer)).toBeDefined();
  });

  it("gets a second machine with its plugin and address", async () => {
    await openCopy();
    write(field("Object"), "Wash: Spulvana W2");
    write(field("Area"), "bay");
    fireEvent.click(button("Add"));

    expect(await screen.findByRole("heading", { name: "Machine wash-2" })).toBeDefined();
    expect(screen.getByText("Plugin spulvana · address tcp://wash-2:502")).toBeDefined();
    expect(onPlan("wash-2")).toBeDefined();

    choose(field("Product"), "Frasmark M5 (cnc)");
    expect(screen.getByText("Plugin frasmark · address opc.tcp://wash-2:4840")).toBeDefined();

    fireEvent.click(button("Remove wash-2"));
    expect(screen.queryByRole("heading", { name: "Machine wash-2" })).toBeNull();
  });

  it("changes the storage rack and what its robot accepts", async () => {
    await openCopy();
    select("storage");

    write(field("Rows"), "6");
    fireEvent.click(field("Tube"));
    fireEvent.click(field("Steel"));
    fireEvent.click(field("Plastic"));
    write(field(/^Max mass/), "2.5");
    expect(field("Aluminum").disabled).toBe(true);
    await waitFor(() => {
      expect(button("Save").disabled).toBe(false);
    });
    fireEvent.click(button("Save"));
    await screen.findByText("All changes are saved.");

    expect(source.factories.get("mine")?.areas["machining"]?.storage).toMatchObject({
      rows: 6,
      robot: {
        accepts: { shapes: ["plate", "block"], materials: ["aluminum"], max_mass: 2.5 },
      },
    });
  });

  it.each([
    ["storage", /^Columns/, ["2", "20"], "5", "Use a whole number from 2 to 12."],
    ["storage", /^Rows/, ["3", "3.5"], "4", "Use a whole number from 2 to 6."],
    ["wash-1", /^Turn d/, ["72", "720"], "270", "Use a number from -360 to 360."],
    ["wash-1", /^x/, ["5", "51"], "0.7", "Use a number from -50 to 50."],
    ["wash-1", /^x/, ["5", ""], "0.7", "Use a number from -50 to 50."],
    ["arm-1", /^Max width/, ["1", "0"], "0.06", "Use a number from 0.001."],
  ])(
    "keeps the old value of %s %s for the wrong number %s",
    async (name, label, texts, old, rule) => {
      await openCopy();
      select(name);

      for (const text of texts) {
        write(field(label), text);
      }
      expect(screen.getByText(rule)).toBeDefined();
      fireEvent.blur(field(label));

      expect(field(label).value).toBe(old);
      expect(screen.queryByText(rule)).toBeNull();
      expect(screen.getByText("All changes are saved.")).toBeDefined();
    },
  );

  it("has no change after a wrong number in a field that the file does not have", async () => {
    await openCopy();
    for (const [name, label, texts] of [
      ["wash-1", /^Max width/, ["1", "0"]],
      ["rack", /^Turn d/, ["7", "720"]],
    ] as const) {
      select(name);
      for (const text of texts) {
        write(field(label), text);
      }
      fireEvent.blur(field(label));
      expect(await screen.findByText("All changes are saved.")).toBeDefined();
      expect(button("Undo").disabled).toBe(true);
    }
  });

  it("moves an object also when the area gets its new name with the same click", async () => {
    await openCopy();
    select("machining");
    field("Name").focus();
    write(field("Name"), "metal");

    drag("wash-1", 10, 0);

    expect(screen.getByRole("heading", { name: "Machine wash-1" })).toBeDefined();
    expect(field(/^x/).value).toBe("0.8");
    expect(onPlan("metal")).toBeDefined();
  });

  it("gets the new name of an object also with a click on a different object", async () => {
    await openCopy();
    select("wash-1");
    field("Name").focus();
    write(field("Name"), "cleaner");

    select("rack");

    expect(screen.getByRole("heading", { name: "Row of places rack" })).toBeDefined();
    expect(onPlan("cleaner")).toBeDefined();
  });

  it("keeps an area selected after it gets a new name", async () => {
    await openCopy();
    select("bay");
    write(field("Name"), "hall");
    fireEvent.blur(field("Name"));
    expect(screen.getByRole("heading", { name: "Area hall" })).toBeDefined();
  });

  it("does not accept a second area or a second dock with one name", async () => {
    await openCopy();
    const taken = "This name is already in use.";
    select("bay");
    write(field("Name"), "machining");
    expect(screen.getByText(taken)).toBeDefined();
    fireEvent.blur(field("Name"));
    expect(field("Name").value).toBe("bay");

    write(field("Object"), "Dock");
    write(field("Area"), "bay");
    fireEvent.click(button("Add"));
    write(field("Name"), "dock-1");
    expect(screen.getByText(taken)).toBeDefined();
    // The dock of a different area can have the same name.
    write(field("Name"), "dock-3");
    expect(screen.queryByText(taken)).toBeNull();
  });

  it("can be saved while the editor checks the last change", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    await waitFor(() => {
      expect(button("Save").disabled).toBe(false);
    });
    drag("wash-1", 10, 0);
    expect(button("Save").disabled).toBe(false);
  });

  it("does not replace the changes of a different page", async () => {
    await openCopy();
    const mine = source.factories.get("mine") ?? never();
    drag("wash-1", 10, 0);
    const newer = { ...mine, longest_delay: 900 };
    source.factories.set("mine", newer);

    fireEvent.click(button("Save"));

    expect((await screen.findByRole("alert")).textContent).toContain("a different one");
    expect(source.factories.get("mine")).toBe(newer);
  });

  it("can be saved with its old name after a different program removed the file", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    source.factories.delete("mine");
    fireEvent.click(button("Save"));
    await screen.findByRole("alert");

    saveCopy("mine");

    expect(await screen.findByText("All changes are saved.")).toBeDefined();
    expect(screen.queryByLabelText("Name of the copy")).toBeNull();
    drag("wash-1", 10, 0);
    fireEvent.click(button("Save"));
    expect(await screen.findByText("All changes are saved.")).toBeDefined();
  });

  it("shows why it was not saved also when the user continues during the save", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    const errors = [{ text: "It is wrong.", paths: [] }];
    vi.spyOn(source, "saveFactory").mockResolvedValueOnce({ kind: "refused", errors });
    fireEvent.click(button("Save"));
    drag("wash-1", 10, 0);
    expect(await screen.findByText("It is wrong.")).toBeDefined();
  });

  it("does not show the reason of an old save after a change", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    vi.spyOn(source, "saveFactory").mockResolvedValueOnce({
      kind: "refused",
      errors: [{ text: "It is wrong.", paths: [] }],
    });
    fireEvent.click(button("Save"));
    await screen.findByText("It is wrong.");

    drag("wash-1", -10, 0);

    expect(await screen.findByText("All changes are saved.")).toBeDefined();
    expect(screen.queryByText("It is wrong.")).toBeNull();
  });

  it("can be saved again and again", async () => {
    await openCopy();
    for (const x of [0.8, 0.9]) {
      drag("wash-1", 10, 0);
      fireEvent.click(button("Save"));
      await screen.findByText("All changes are saved.");
      expect(source.factories.get("mine")?.areas["machining"]?.machines).toMatchObject([
        { position: [x, 4] },
      ]);
    }
  });

  it("has no changes when the user brings an object back", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    drag("wash-1", -10, 0);
    drag("vehicle-1", 5, 5);
    expect(await screen.findByText("All changes are saved.")).toBeDefined();
  });

  it("gets a new name for an object only when the name is correct", async () => {
    await openCopy();
    select("wash-1");

    write(field("Name"), "Wash 1");
    expect(screen.getByText(/Use small letters/)).toBeDefined();
    fireEvent.blur(field("Name"));
    expect(field("Name").value).toBe("wash-1");

    write(field("Name"), "cleaner");
    fireEvent.keyDown(field("Name"), { key: "Enter" });
    expect(screen.getByRole("heading", { name: "Machine cleaner" })).toBeDefined();
    expect(screen.getByText("Plugin spulvana · address tcp://cleaner:502")).toBeDefined();
  });

  it("changes with the keys", async () => {
    await openCopy();
    fireEvent.keyDown(onPlan("wash-1"), { key: "ArrowRight" });
    fireEvent.keyDown(onPlan("wash-1"), { key: "ArrowUp" });
    fireEvent.keyDown(onPlan("wash-1"), { key: "R" });
    expect([/^x/, /^y/, /^Turn d/].map((name) => field(name).value)).toEqual(["0.75", "4.05", "0"]);

    fireEvent.keyDown(onPlan("wash-1"), { key: "Delete" });
    expect(screen.queryByRole("heading", { name: "Machine wash-1" })).toBeNull();
  });

  it("goes back in one step after many steps with the keys", async () => {
    await openCopy();
    fireEvent.keyDown(onPlan("wash-1"), { key: "ArrowRight" });
    fireEvent.keyDown(onPlan("wash-1"), { key: "ArrowRight" });
    expect(field(/^x/).value).toBe("0.8");

    fireEvent.click(button("Undo"));
    expect(field(/^x/).value).toBe("0.7");
  });

  it("loses only one object when the user presses Delete two times", async () => {
    await openCopy();
    write(field("Object"), "Wash: Spulvana W2");
    fireEvent.click(button("Add"));
    onPlan("wash-1").focus();
    fireEvent.keyDown(document.activeElement ?? document.body, { key: "Delete" });
    fireEvent.keyDown(document.activeElement ?? document.body, { key: "Delete" });
    expect(screen.queryByRole("button", { name: /^wash-1,/ })).toBeNull();
    expect(onPlan("wash-2")).toBeDefined();
  });

  it("keeps the last area", async () => {
    await openCopy();
    fireEvent.keyDown(onPlan("bay"), { key: "Delete" });
    fireEvent.keyDown(onPlan("machining"), { key: "Delete" });
    expect(onPlan("machining")).toBeDefined();
    select("arm-1");
    expect(button("Remove the area machining").disabled).toBe(true);
  });

  it("has no limit when the user makes the field empty", async () => {
    await openCopy();
    select("arm-1");
    expect(field(/^Max width/).value).toBe("0.06");

    write(field(/^Max width/), "");
    fireEvent.blur(field(/^Max width/));

    expect(field(/^Max width/).value).toBe("");
  });

  it("starts a vehicle at the nearest dock", async () => {
    await openCopy();
    // From the dock of the bay at (0.65, 0) to the dock of the machining area at (-0.35, 3.35).
    drag("vehicle-1", -80, -300);
    expect(screen.getByLabelText<HTMLSelectElement>("Dock at the start").value).toBe(
      "machining/dock-1",
    );
  });

  it("asks before it loses changes", async () => {
    await openCopy();
    const isStopped = (): boolean =>
      !window.dispatchEvent(new Event("beforeunload", { cancelable: true }));
    expect(isStopped()).toBe(false);
    drag("wash-1", 10, 0);
    // The browser asks when the user closes the page.
    expect(isStopped()).toBe(true);
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);

    write(screen.getByLabelText("Factory"), "standard");
    expect(confirm).toHaveBeenCalledOnce();
    expect(screen.getByLabelText<HTMLSelectElement>("Factory").value).toBe("mine");

    confirm.mockReturnValue(true);
    write(screen.getByLabelText("Factory"), "standard");
    expect(await screen.findByText(/Nobody can change the standard factory/)).toBeDefined();
  });
});

describe("a problem", () => {
  it("of a factory file is visible", async () => {
    vi.spyOn(source, "readFactories").mockResolvedValue([
      { name: "broken", isReadOnly: false },
      { name: "standard", isReadOnly: true },
    ]);
    await openStandard();
    write(screen.getByLabelText("Factory"), "broken");
    expect((await screen.findByRole("alert")).textContent).toContain("broken.yaml cannot be read");
  });

  it("of a factory file does not keep the warning about lost changes", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    const open = vi.spyOn(source, "openFactory");
    open.mockResolvedValueOnce({ kind: "problems", problems: ["It is broken."] });
    write(screen.getByLabelText("Factory"), "standard");
    await screen.findByText("It is broken.");

    write(screen.getByLabelText("Factory"), "mine");

    await screen.findByText("All changes are saved.");
    expect(confirm).toHaveBeenCalledOnce();
  });

  it("of the connection goes away when the user tries it again", async () => {
    await openCopy();
    vi.spyOn(source, "openFactory").mockRejectedValueOnce(new Error("Failed to fetch"));
    write(screen.getByLabelText("Factory"), "standard");
    expect((await screen.findByRole("alert")).textContent).toContain("Failed to fetch");

    drag("wash-1", 10, 0);
    const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    fireEvent.click(button("Try again"));
    expect(confirm).toHaveBeenCalledOnce();
    expect(onPlan("wash-1")).toBeDefined();
    expect(screen.getByRole("alert")).toBeDefined();

    confirm.mockReturnValueOnce(true);
    fireEvent.click(button("Try again"));

    expect(await screen.findByText(/Nobody can change the standard factory/)).toBeDefined();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("cannot come from a change while a different factory opens", async () => {
    await openCopy();
    let answer: (factory: OpenedFactory) => void = () => undefined;
    const open = vi.spyOn(source, "openFactory");
    open.mockReturnValueOnce(
      new Promise((resolve) => {
        answer = resolve;
      }),
    );
    expect(onPlan("wash-1").closest("[inert]")).toBeNull();

    write(screen.getByLabelText("Factory"), "standard");
    write(screen.getByLabelText("Factory"), "standard");

    expect(open).toHaveBeenCalledOnce();
    expect(onPlan("wash-1").closest("[inert]")).not.toBeNull();
    answer({ kind: "factory", factory: exampleFactory, revision: "1" });
    expect(await screen.findByText(/Nobody can change the standard factory/)).toBeDefined();
    expect(onPlan("wash-1").closest("[inert]")).toBeNull();
  });

  it("after a copy does not ask about changes that are in the copy", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    vi.spyOn(source, "openFactory").mockRejectedValueOnce(new Error("Failed to fetch"));
    saveCopy("other");
    expect((await screen.findByRole("alert")).textContent).toContain("Failed to fetch");

    const confirm = vi.spyOn(window, "confirm");
    fireEvent.click(button("Try again"));

    expect(await screen.findByText("./start.sh one-part --factory other")).toBeDefined();
    expect(confirm).not.toHaveBeenCalled();
  });

  it("of the editor program is visible", async () => {
    vi.spyOn(source, "readProducts").mockRejectedValueOnce(new Error("Failed to fetch"));
    render(<App source={source} />);
    expect((await screen.findByRole("alert")).textContent).toContain("Failed to fetch");

    fireEvent.click(button("Try again"));
    expect(await screen.findByText("No errors")).toBeDefined();
  });

  it("of a check is visible until the check is possible again", async () => {
    await openCopy();
    const check = vi.spyOn(source, "checkFactory").mockRejectedValue(new Error("Failed to fetch"));
    vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
    onTestFinished(() => {
      vi.useRealTimers();
    });
    drag("wash-1", 10, 0);
    await act(() => Promise.resolve());
    expect(screen.getByRole("alert").textContent).toContain("Failed to fetch");
    // The old result is not the one of this factory.
    expect(screen.queryByText("No errors")).toBeNull();

    // The page tries it again, and the user does nothing.
    check.mockRestore();
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByText("No errors")).toBeDefined();
  });

  it("that is only a hint is visible, and does not block the save", async () => {
    await openCopy();
    drag("wash-1", 10, 0);
    await waitFor(() => {
      expect(button("Save").disabled).toBe(false);
    });
    const hints = within(screen.getByRole("region", { name: "Hints" }));
    expect(hints.getByText("The factory has no reject place.")).toBeDefined();
  });

  it("of a scenario is visible, but does not block the save", async () => {
    await openStandard();
    expect(screen.getByText("The factory can do 1 of 2 scenarios.")).toBeDefined();
    expect(screen.getByText("The area bay has 0 bay places.")).toBeDefined();
  });
});
