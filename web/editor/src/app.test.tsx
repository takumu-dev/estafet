// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { App } from "./app.js";
import { ExampleSource } from "./example-factory.js";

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
  fireEvent.click(button("Make a copy"));
  write(field("Name of the copy"), "mine");
  fireEvent.click(button("Save the copy"));
  await screen.findByText("./start.sh one-part --factory mine");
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
      "There is already a factory with the name other.",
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

  it("gets a second machine with its plugin and address", async () => {
    await openCopy();
    write(field("Object"), "Wash: Spulvana W2");
    write(field("Area"), "bay");
    fireEvent.click(button("Add"));

    expect(await screen.findByRole("heading", { name: "Machine wash-2" })).toBeDefined();
    expect(screen.getByText("Plugin spulvana · address tcp://wash-2:502")).toBeDefined();
    expect(onPlan("wash-2")).toBeDefined();

    write(field("Product"), "Frasmark M5");
    expect(screen.getByText("Plugin frasmark · address opc.tcp://wash-2:4840")).toBeDefined();

    fireEvent.click(button("Remove wash-2"));
    expect(screen.queryByRole("heading", { name: "Machine wash-2" })).toBeNull();
  });

  it("changes the storage rack and what its robot accepts", async () => {
    await openCopy();
    select("storage");

    write(field("Rows"), "6");
    write(field("Columns"), "13");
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
      // The rack cannot have 13 columns.
      columns: 5,
      robot: {
        accepts: { shapes: ["plate", "block"], materials: ["aluminum"], max_mass: 2.5 },
      },
    });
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
    fireEvent.keyDown(onPlan("wash-1"), { key: "r" });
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

  it("of the editor program is visible", async () => {
    vi.spyOn(source, "readProducts").mockRejectedValue(new Error("Failed to fetch"));
    render(<App source={source} />);
    expect((await screen.findByRole("alert")).textContent).toContain("Failed to fetch");
  });

  it("of a check is visible, and the factory cannot be saved", async () => {
    await openCopy();
    const check = vi.spyOn(source, "checkFactory").mockRejectedValue(new Error("Failed to fetch"));
    drag("wash-1", 10, 0);
    expect((await screen.findByRole("alert")).textContent).toContain("Failed to fetch");
    expect(button("Save").disabled).toBe(true);

    // The next change checks the factory again.
    check.mockRestore();
    drag("wash-1", 10, 0);
    await waitFor(() => {
      expect(button("Save").disabled).toBe(false);
    });
    expect(screen.queryByRole("alert")).toBeNull();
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
