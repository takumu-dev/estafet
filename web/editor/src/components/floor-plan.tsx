import { useRef, useState, type KeyboardEvent, type PointerEvent, type ReactElement } from "react";
import { flushSync } from "react-dom";
import type { CheckedFactory } from "../checked-factory.js";
import type { Point, Shape } from "../editor-source.js";
import type { Factory, Position } from "../factory.js";
import { distance, plus, snap } from "../geometry.js";
import {
  allObjects,
  floorObjects,
  floorObjectsOf,
  objectAt,
  startOf,
  type AreaObject,
  type FactoryObject,
  type FloorObject,
  type VehicleObject,
} from "../objects.js";
import { labelOf, topOf } from "../label.js";
import { countText, describeObject } from "../text.js";
import { metersPerPixel, toSvg, viewBoxOf, wholeMeters, type ViewBox } from "../view-box.js";

/** A movement that is shorter is only a click, in pixels. */
const clickPixels = 4;
/** With the arrow keys, an object moves in steps of 5 cm. */
const keyMoves: Partial<Record<string, Position>> = {
  ArrowLeft: [-0.05, 0],
  ArrowRight: [0.05, 0],
  ArrowUp: [0, 0.05],
  ArrowDown: [0, -0.05],
};

/** An object that the user moves with the mouse now. */
interface Drag {
  readonly path: string;
  readonly pointer: number;
  readonly start: Position;
  /** The movement in metres. It is undefined until the pointer moved more than for a click. */
  readonly by: Position | undefined;
}

export interface FloorPlanProps {
  factory: Factory;
  checked: CheckedFactory;
  selected: string | undefined;
  isReadOnly: boolean;
  onSelect: (path: string | undefined) => void;
  /** `field` is the same for all steps with the keys. */
  onMove: (object: FactoryObject, position: Position, field?: string) => void;
  onStart: (vehicle: VehicleObject, dock: FloorObject) => void;
  onTurn: (object: FactoryObject) => void;
  onRemove: (object: FactoryObject) => void;
}

/** The factory from above. The user selects and moves the objects with the mouse or the keys. */
export function FloorPlan(props: FloorPlanProps): ReactElement {
  const { factory, checked, selected, isReadOnly } = props;
  const plan = useRef<SVGSVGElement>(null);
  const [drag, setDrag] = useState<Drag>();
  const dragged = drag && objectAt(factory, drag.path);
  const view = viewBoxOf(factory);

  const movementOf = (object: FactoryObject): Position => {
    const isWithArea = dragged?.kind === "area" && "area" in object;
    const isDragged = isWithArea ? object.area === dragged.name : object.path === dragged?.path;
    return (isDragged ? drag?.by : undefined) ?? [0, 0];
  };

  const grab = (object: FactoryObject, event: PointerEvent): void => {
    if (event.button !== 0) {
      return;
    }
    event.stopPropagation();
    props.onSelect(object.path);
    if (!isReadOnly) {
      plan.current?.setPointerCapture(event.pointerId);
      const start: Position = [event.clientX, event.clientY];
      setDrag({ path: object.path, pointer: event.pointerId, start, by: undefined });
    }
  };

  const move = (event: PointerEvent): void => {
    if (!drag || !dragged || !plan.current || event.pointerId !== drag.pointer) {
      return;
    }
    const [startX, startY] = drag.start;
    const [right, down] = [event.clientX - startX, event.clientY - startY];
    if (!drag.by && Math.hypot(right, down) < clickPixels) {
      return;
    }
    const meters = metersPerPixel(view, plan.current.getBoundingClientRect());
    const by: Position = [right * meters, -down * meters];
    setDrag({ ...drag, by: snapMovement(factory, dragged, by) });
  };

  const drop = (): void => {
    if (drag?.by && dragged) {
      const from = positionOf(factory, dragged);
      const to = from && plus(from, drag.by);
      if (to && dragged.kind === "vehicle") {
        const dock = nearestDock(factory, to);
        if (dock) {
          props.onStart(dragged, dock);
        }
      } else if (to) {
        props.onMove(dragged, to);
      }
    }
    setDrag(undefined);
  };

  const press = (object: FactoryObject, event: KeyboardEvent<SVGElement>): void => {
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      props.onSelect(object.path);
    }
    if (isReadOnly || event.ctrlKey || event.metaKey || event.altKey) {
      return;
    }
    const by = keyMoves[event.key];
    const from = positionOf(factory, object);
    if (by && from && object.kind !== "vehicle") {
      event.preventDefault();
      props.onSelect(object.path);
      props.onMove(object, plus(from, by), "keys");
    } else if (event.key.toLowerCase() === "r") {
      props.onTurn(object);
    } else if (event.key === "Delete") {
      // The next object can get the element of this one. A second key press must not remove it.
      event.currentTarget.blur();
      props.onRemove(object);
    }
  };

  const propsOf = (object: FactoryObject): ObjectProps => {
    const errors = checked.errorsOf(object);
    const states = [
      ...(object.path === selected ? ["is-selected"] : []),
      ...(errors.length > 0 ? ["has-error"] : []),
      ...(isReadOnly ? [] : ["is-movable"]),
    ];
    return {
      className: ["plan-object", `plan-${object.kind}`, ...states].join(" "),
      role: "button",
      tabIndex: 0,
      "aria-pressed": object.path === selected,
      "aria-label": [
        object.name,
        describeObject(object),
        ...(errors.length > 0 ? [countText(errors.length, "error", "errors")] : []),
      ].join(", "),
      onPointerDown: (event) => {
        grab(object, event);
      },
      onKeyDown: (event) => {
        press(object, event);
      },
    };
  };

  const objects = allObjects(factory);
  const items = floorObjects(factory).sort(
    (one, other) => Number(one.kind === "arm") - Number(other.kind === "arm"),
  );
  const areas = objects.filter((object) => object.kind === "area");
  const vehicles = objects.filter((object) => object.kind === "vehicle");
  const areaNames = Object.keys(factory.areas);
  // An area can get a new name while the mouse is on one of its objects, and the element must stay.
  const keyOf = (area: string, path: string): string =>
    `${String(areaNames.indexOf(area))}${path.slice(`$.areas.${area}`.length)}`;
  return (
    <svg
      ref={plan}
      className="plan"
      viewBox={[view.left, -view.bottom - view.height, view.width, view.height].join(" ")}
      role="group"
      aria-label="Floor plan"
      onPointerDownCapture={() => {
        // The click selects a different object before a field loses the focus. The new name in the
        // field would then be lost.
        const { activeElement } = document;
        if (activeElement instanceof HTMLElement) {
          // The page must have the new name of an area before the click selects one of its objects.
          flushSync(() => {
            activeElement.blur();
          });
        }
      }}
      onPointerDown={() => {
        props.onSelect(undefined);
      }}
      onPointerMove={move}
      onPointerUp={drop}
      onPointerCancel={() => {
        setDrag(undefined);
      }}
    >
      <Grid view={view} />
      {floorObjects(factory).map((object) => (
        <Reach
          key={keyOf(object.area, object.path)}
          center={plus(object.entry.position, movementOf(object))}
          radius={checked.shapeOf(object)?.reach ?? 0}
        />
      ))}
      {areas.map((area) => (
        <AreaName
          key={keyOf(area.name, area.path)}
          area={area}
          hasError={checked.errorsOf(area).length > 0}
          top={topOfArea(area, checked)}
          by={movementOf(area)}
          {...propsOf(area)}
        />
      ))}
      {/* An arm is small, so it is above the other objects. */}
      {items.map((object) => (
        <FloorItem
          key={keyOf(object.area, object.path)}
          object={object}
          checked={checked}
          by={movementOf(object)}
          {...propsOf(object)}
        />
      ))}
      {vehicles.map((vehicle) => {
        const dock = startOf(factory, vehicle.entry);
        return (
          dock && (
            <VehicleItem
              key={vehicle.path}
              vehicle={vehicle}
              dock={dock}
              checked={checked}
              by={plus(movementOf(vehicle), movementOf(dock))}
              {...propsOf(vehicle)}
            />
          )
        );
      })}
    </svg>
  );
}

interface ObjectProps {
  className: string;
  role: "button";
  tabIndex: 0;
  "aria-pressed": boolean;
  "aria-label": string;
  onPointerDown: (event: PointerEvent) => void;
  onKeyDown: (event: KeyboardEvent<SVGElement>) => void;
}

function positionOf(factory: Factory, object: FactoryObject): Position | undefined {
  switch (object.kind) {
    case "area":
      return object.entry.arm.position;
    case "vehicle":
      return startOf(factory, object.entry)?.entry.position;
    case "fleet manager":
      return undefined;
    case "arm":
    case "machine":
    case "places":
    case "dock":
    case "storage":
      return object.entry.position;
  }
}

/** The new position is on the grid, and not the movement. */
function snapMovement(factory: Factory, object: FactoryObject, by: Position): Position {
  const from = positionOf(factory, object);
  if (!from || object.kind === "vehicle") {
    return by;
  }
  const [x, y] = snap(plus(from, by));
  return [x - from[0], y - from[1]];
}

function nearestDock(factory: Factory, position: Position): FloorObject | undefined {
  const space = (dock: FloorObject): number => distance(dock.entry.position, position);
  return floorObjects(factory)
    .filter((object) => object.kind === "dock")
    .sort((one, other) => space(one) - space(other))
    .at(0);
}

/** The y of the highest point of an area, with the circle of its arm. */
function topOfArea(area: AreaObject, checked: CheckedFactory): number {
  return Math.max(
    ...floorObjectsOf(area.name, area.entry).map((object) => {
      const shape = checked.shapeOf(object);
      return object.entry.position[1] + Math.max(topOf(shape, turnOf(object)), shape?.reach ?? 0);
    }),
  );
}

/** An arm has no front side, so it has no turn. */
function turnOf(object: FloorObject): number {
  return object.kind === "arm" ? 0 : (object.entry.turn ?? 0);
}

function Grid({ view }: { view: ViewBox }): ReactElement {
  const [right, top] = [view.left + view.width, view.bottom + view.height];
  return (
    <g className="plan-grid" aria-hidden="true">
      {wholeMeters(view.left, view.width).map((x) => (
        <line key={x} x1={x} x2={x} y1={-view.bottom} y2={-top} />
      ))}
      {wholeMeters(view.bottom, view.height).map((y) => (
        <line key={y} x1={view.left} x2={right} y1={-y} y2={-y} />
      ))}
      {wholeMeters(view.left, view.width - 1).map((x) => (
        <text key={x} x={x + 0.04} y={-view.bottom - 0.05}>
          {x} m
        </text>
      ))}
      {wholeMeters(view.bottom + 1, view.height - 2).map((y) => (
        <text key={y} x={view.left + 0.04} y={-y - 0.05}>
          {y} m
        </text>
      ))}
    </g>
  );
}

function Reach({ center, radius }: { center: Position; radius: number }): ReactElement | null {
  const [x, y] = toSvg(center);
  return radius > 0 ? <circle className="plan-reach" cx={x} cy={y} r={radius} /> : null;
}

/** The name of an area is above all its objects. The user moves the area with it. */
function AreaName({
  area,
  top,
  by,
  hasError,
  ...props
}: {
  area: AreaObject;
  top: number;
  by: Position;
  hasError: boolean;
} & ObjectProps): ReactElement {
  const [x, y] = toSvg(plus([area.entry.arm.position[0], top], by));
  return (
    <g {...props} transform={`translate(${String(x)} ${String(y - 0.2)})`}>
      <text className="plan-area-name">{area.name}</text>
      {hasError && <ErrorMark transform="translate(0 -0.22)" />}
    </g>
  );
}

function pointsOf(corners: readonly Point[]): string {
  return corners.map(({ x, y }) => `${String(x)},${String(-y)}`).join(" ");
}

function transformOf(position: Position, turn: number): string {
  const [x, y] = toSvg(position);
  // The turn is counterclockwise. In SVG, a positive angle is clockwise.
  return `translate(${String(x)} ${String(y)}) rotate(${String(-turn)})`;
}

function FloorItem({
  object,
  checked,
  by,
  ...props
}: {
  object: FloorObject;
  checked: CheckedFactory;
  by: Position;
} & ObjectProps): ReactElement {
  const shape = checked.shapeOf(object);
  const position = plus(object.entry.position, by);
  const turn = turnOf(object);
  return (
    <g {...props}>
      <title>{object.name}</title>
      <g transform={transformOf(position, turn)}>
        {shape && shape.entrance.length > 0 && (
          <polygon className="plan-entrance" points={pointsOf(shape.entrance)} />
        )}
        {shape?.outlines.map((outline, index) => (
          <polygon className="plan-outline" key={index} points={pointsOf(outline)} />
        ))}
        {(object.kind === "places" || object.kind === "storage") &&
          shape?.places.map((place) => (
            <circle className="plan-place" key={place.name} cx={place.x} cy={-place.y} r={0.03} />
          ))}
      </g>
      <Label
        position={position}
        turn={turn}
        shape={shape}
        isRow={object.kind === "places"}
        name={object.name}
        hasError={checked.errorsOf(object).length > 0}
      />
    </g>
  );
}

function VehicleItem({
  vehicle,
  dock,
  checked,
  by,
  ...props
}: {
  vehicle: VehicleObject;
  dock: FloorObject;
  checked: CheckedFactory;
  by: Position;
} & ObjectProps): ReactElement {
  const shape = checked.shapeOf(dock);
  const [outline = []] = shape?.outlines ?? [];
  const position = plus(dock.entry.position, by);
  const turn = turnOf(dock);
  return (
    <g {...props}>
      <title>{vehicle.name}</title>
      <g transform={`${transformOf(position, turn)} scale(0.8)`}>
        <polygon className="plan-outline" points={pointsOf(outline)} />
      </g>
      <Label
        position={position}
        turn={turn}
        shape={shape}
        isRow={false}
        name={vehicle.name}
        hasError={checked.errorsOf(vehicle).length > 0}
      />
    </g>
  );
}

/** The name of an object, with a mark when it has an error. The color is never the only sign. */
function Label({
  position,
  turn,
  shape,
  isRow,
  name,
  hasError,
}: {
  position: Position;
  turn: number;
  shape: Shape | undefined;
  isRow: boolean;
  name: string;
  hasError: boolean;
}): ReactElement {
  const { center, angle } = labelOf(shape, turn, isRow);
  // The first turn is the one of the object. After it, the text gets its own angle on the screen.
  const place = `translate(${String(center.x)} ${String(-center.y)}) rotate(${String(turn - angle)})`;
  return (
    <g transform={`${transformOf(position, turn)} ${place}`} aria-hidden="true">
      <text className="plan-name">{name}</text>
      {hasError && <ErrorMark transform={`rotate(${String(angle)}) translate(0 -0.16)`} />}
    </g>
  );
}

function ErrorMark({ transform }: { transform: string }): ReactElement {
  return (
    <g className="plan-error" transform={transform} aria-hidden="true">
      <circle r={0.09} />
      <text>!</text>
    </g>
  );
}
