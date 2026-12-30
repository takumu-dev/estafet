import { z } from "zod";

/*
 * The contents of a factory file. The file api/factory-file/factory.schema.json explains each
 * field. These schemas keep the fields that they do not know, so that a save loses nothing. The
 * known fields come first in the file that the editor writes, in the sequence of these schemas.
 */

export const shapes = ["plate", "block", "tube"] as const;
export const materials = ["aluminum", "steel", "plastic"] as const;
export const placeTypes = ["waiting", "bay", "reject"] as const;

/** x and y on the floor, in metres. */
const positionSchema = z.tuple([z.number(), z.number()]);

const acceptsSchema = z.looseObject({
  shapes: z.array(z.enum(shapes)).optional(),
  materials: z.array(z.enum(materials)).optional(),
  max_width: z.number().optional(),
  max_mass: z.number().optional(),
});

const deviceFields = {
  vendor: z.string(),
  model: z.string(),
  plugin: z.string(),
  address: z.string(),
  settings: z.unknown().optional(),
  accepts: acceptsSchema.optional(),
};

const deviceSchema = z.looseObject({ name: z.string(), ...deviceFields });

const armSchema = deviceSchema.extend({ position: positionSchema });

const machineSchema = z.looseObject({
  name: z.string(),
  type: z.string(),
  ...deviceFields,
  position: positionSchema,
  turn: z.number().optional(),
});

const placesSchema = z.looseObject({
  name: z.string(),
  type: z.enum(placeTypes),
  count: z.number(),
  position: positionSchema,
  turn: z.number().optional(),
});

const dockSchema = z.looseObject({
  name: z.string(),
  position: positionSchema,
  turn: z.number().optional(),
});

const storageSchema = z.looseObject({
  name: z.string(),
  rows: z.number(),
  columns: z.number(),
  position: positionSchema,
  turn: z.number().optional(),
  robot: deviceSchema,
});

const areaSchema = z.looseObject({
  arm: armSchema,
  machines: z.array(machineSchema).optional(),
  places: z.array(placesSchema).optional(),
  docks: z.array(dockSchema).optional(),
  storage: storageSchema.optional(),
});

const vehicleSchema = z.looseObject({
  name: z.string(),
  vendor: z.string(),
  model: z.string(),
  /** The area and the dock, for example machining/dock-1. */
  start: z.string(),
});

const plannedTimesSchema = z.looseObject({
  arm_move: z.number(),
  storage_move: z.number().optional(),
  vehicle_trip: z.looseObject({}).optional(),
});

export const factorySchema = z.looseObject({
  version: z.number(),
  name: z.string(),
  planned_times: plannedTimesSchema,
  longest_delay: z.number().optional(),
  areas: z.record(z.string(), areaSchema),
  fleet_manager: deviceSchema.optional(),
  vehicles: z.array(vehicleSchema).optional(),
});

export type Position = z.infer<typeof positionSchema>;
export type Accepts = z.infer<typeof acceptsSchema>;
export type Device = z.infer<typeof deviceSchema>;
export type Machine = z.infer<typeof machineSchema>;
export type Places = z.infer<typeof placesSchema>;
export type PlaceType = Places["type"];
export type Dock = z.infer<typeof dockSchema>;
export type Storage = z.infer<typeof storageSchema>;
export type Area = z.infer<typeof areaSchema>;
export type Vehicle = z.infer<typeof vehicleSchema>;
export type PlannedTimes = z.infer<typeof plannedTimesSchema>;
export type Factory = z.infer<typeof factorySchema>;
