import { z } from "zod";
import { factorySchema, type Factory } from "./factory.js";
import { productSchema, type Product } from "./products.js";

const pointSchema = z.object({ x: z.number(), y: z.number() });

const shapeSchema = z.object({
  path: z.string(),
  outlines: z.array(z.array(pointSchema)),
  entrance: z.array(pointSchema),
  places: z.array(z.object({ name: z.string(), x: z.number(), y: z.number() })),
  reach: z.number().nullable(),
});

const errorSchema = z.object({ text: z.string(), paths: z.array(z.string()) });

const checkSchema = z.object({
  errors: z.array(errorSchema),
  hints: z.array(z.string()),
  objects: z.array(shapeSchema),
  scenarios: z.array(z.object({ name: z.string(), problems: z.array(z.string()) })),
});

const summarySchema = z.object({ name: z.string(), isReadOnly: z.boolean() });

export type Point = z.infer<typeof pointSchema>;
/** How an object looks from above, relative to its position and without its turn. */
export type Shape = z.infer<typeof shapeSchema>;
export type FactoryError = z.infer<typeof errorSchema>;
export type FactoryCheck = z.infer<typeof checkSchema>;
export type FactorySummary = z.infer<typeof summarySchema>;

/** A factory, or why the editor cannot use its file. */
export type OpenedFactory =
  | {
      readonly kind: "factory";
      readonly factory: Factory;
      /** It is different after each change of the file. */
      readonly revision: string;
    }
  | { readonly kind: "problems"; readonly problems: readonly string[] };

/** The new revision of the file, or why the factory is not saved. */
export type SaveResult =
  | { readonly kind: "saved"; readonly revision: string }
  | { readonly kind: "refused"; readonly errors: readonly FactoryError[] };

/** The page gets the factories from here, and it does not know the API of the editor. */
export interface EditorSource {
  readFactories(): Promise<FactorySummary[]>;
  readProducts(): Promise<Product[]>;
  openFactory(name: string): Promise<OpenedFactory>;
  checkFactory(factory: Factory): Promise<FactoryCheck>;
  /**
   * Saves a factory without an error. The revision is the one of the file that the user changed. It
   * is undefined for a new factory, which never replaces a file.
   */
  saveFactory(name: string, factory: Factory, revision: string | undefined): Promise<SaveResult>;
}

/** The longest time for an answer. The check of a very large factory needs some seconds. */
const answerMs = 30_000;

const answerSchema = z.object({
  data: z.unknown(),
  errors: z.array(z.object({ message: z.string() })).optional(),
});

/** Reads and saves the factories with the GraphQL API of the editor. */
export function connectEditor(url: string): EditorSource {
  async function ask<Data>(
    schema: z.ZodType<Data>,
    query: string,
    variables: Record<string, unknown> = {},
  ): Promise<Data> {
    const response = await fetch(url, {
      method: "POST",
      headers: { "content-type": "application/json", accept: "application/json" },
      body: JSON.stringify({ query, variables }),
      signal: AbortSignal.timeout(answerMs),
    });
    if (!response.ok) {
      throw new Error(await response.text());
    }
    const answer = answerSchema.parse(await response.json());
    const [error] = answer.errors ?? [];
    if (error) {
      throw new Error(error.message);
    }
    return schema.parse(answer.data);
  }

  return {
    async readFactories() {
      const schema = z.object({ factories: z.array(summarySchema) });
      return (await ask(schema, "{ factories { name isReadOnly } }")).factories;
    },

    async readProducts() {
      const schema = z.object({ products: z.array(productSchema) });
      return (await ask(schema, "{ products { kind vendor model plugin type address } }")).products;
    },

    async openFactory(name) {
      const schema = z.object({
        factory: z
          .object({
            revision: z.string(),
            content: factorySchema.nullable(),
            problems: z.array(z.string()),
          })
          .nullable(),
      });
      const query = "query ($name: String!) { factory(name: $name) { revision content problems } }";
      const { factory } = await ask(schema, query, { name });
      if (!factory) {
        return { kind: "problems", problems: [`There is no factory with the name ${name}.`] };
      }
      return factory.content
        ? { kind: "factory", factory: factory.content, revision: factory.revision }
        : { kind: "problems", problems: factory.problems };
    },

    async checkFactory(factory) {
      const schema = z.object({ checkFactory: checkSchema });
      const query = `query ($factory: FactoryContent!) {
        checkFactory(factory: $factory) {
          errors { text paths }
          hints
          objects { path outlines { x y } entrance { x y } places { name x y } reach }
          scenarios { name problems }
        }
      }`;
      return (await ask(schema, query, { factory })).checkFactory;
    },

    async saveFactory(name, factory, revision) {
      const schema = z.object({
        saveFactory: z.object({ revision: z.string().nullable(), errors: z.array(errorSchema) }),
      });
      const query = `mutation ($name: String!, $factory: FactoryContent!, $revision: String) {
        saveFactory(name: $name, factory: $factory, revision: $revision) {
          revision
          errors { text paths }
        }
      }`;
      const { saveFactory: result } = await ask(schema, query, { name, factory, revision });
      return result.revision === null
        ? { kind: "refused", errors: result.errors }
        : { kind: "saved", revision: result.revision };
    },
  };
}
