import { useCallback, useEffect, useState, type ReactElement } from "react";
import { FactoryView } from "./components/factory-view.js";
import { SelectField } from "./components/fields.js";
import type { EditorSource, FactorySummary, OpenedFactory } from "./editor-source.js";
import type { PlannedTimes } from "./factory.js";
import type { Product } from "./products.js";
import { messageOf } from "./use-check.js";

/** The factory of the scenarios. */
const firstFactory = "small";

/** What the page reads one time at the start. */
interface Basics {
  readonly products: readonly Product[];
  readonly plannedTimes: Partial<PlannedTimes>;
}

interface Opened {
  readonly summary: FactorySummary;
  readonly content: OpenedFactory;
  readonly isNew: boolean;
  /** How many factories the page opened. One factory can be opened again with a changed file. */
  readonly count: number;
}

/** Why the last step was not possible. */
interface Failure {
  readonly text: string;
  /** The factory that the page did not open. It is undefined when the page did not start. */
  readonly factory: { readonly name: string; readonly isNew: boolean } | undefined;
}

export function App({ source }: { source: EditorSource }): ReactElement {
  const [basics, setBasics] = useState<Basics>();
  const [factories, setFactories] = useState<readonly FactorySummary[]>([]);
  const [opened, setOpened] = useState<Opened>();
  const [failure, setFailure] = useState<Failure>();
  const [starts, setStarts] = useState(1);
  const [hasChanges, setHasChanges] = useState(false);
  const [isOpening, setIsOpening] = useState(false);

  const open = useCallback(
    async (name: string, isNew: boolean) => {
      setIsOpening(true);
      try {
        const [all, content] = await Promise.all([
          source.readFactories(),
          source.openFactory(name),
        ]);
        const summary = all.find((one) => one.name === name) ?? { name, isReadOnly: true };
        setFactories(all);
        setOpened((last) => ({ summary, content, isNew, count: (last?.count ?? 0) + 1 }));
        setFailure(undefined);
      } catch (error) {
        setFailure({ text: messageOf(error), factory: { name, isNew } });
      } finally {
        setIsOpening(false);
      }
    },
    [source],
  );

  useEffect(() => {
    const start = async (): Promise<void> => {
      try {
        const [products, first] = await Promise.all([
          source.readProducts(),
          source.openFactory(firstFactory),
        ]);
        const plannedTimes = first.kind === "factory" ? first.factory.planned_times : {};
        setBasics({ products, plannedTimes });
        await open(firstFactory, false);
      } catch (error) {
        setFailure({ text: messageOf(error), factory: undefined });
      }
    };
    void start();
  }, [source, open, starts]);

  const onCopied = useCallback(
    (name: string) => {
      void open(name, true);
    },
    [open],
  );

  // A file with an error has no changes.
  const isChanged = hasChanges && opened?.content.kind === "factory";
  const leave = (name: string): void => {
    if (isOpening) {
      return;
    }
    const question = "There are changes that are not saved. Do you want to lose them?";
    if (!isChanged || window.confirm(question)) {
      void open(name, false);
    }
  };
  const tryAgain = ({ factory }: Failure): void => {
    if (factory?.isNew) {
      // The new copy has all changes.
      void open(factory.name, true);
    } else if (factory) {
      leave(factory.name);
    } else {
      setStarts(starts + 1);
    }
  };

  return (
    <main className="editor-page">
      <header>
        <h1>Estafet factory editor</h1>
        {opened && (
          <SelectField
            label="Factory"
            value={opened.summary.name}
            options={factories.map(({ name, isReadOnly }) => ({
              value: name,
              text: isReadOnly ? `${name} (read-only)` : name,
            }))}
            onChange={(name) => {
              leave(name);
            }}
          />
        )}
      </header>
      {failure !== undefined && (
        <div className="message message-error" role="alert">
          <strong>The editor does not answer.</strong> {failure.text}{" "}
          <button
            type="button"
            onClick={() => {
              tryAgain(failure);
            }}
          >
            Try again
          </button>
        </div>
      )}
      {!opened && failure === undefined && <p role="status">The page reads the factories.</p>}
      {basics && opened?.content.kind === "factory" && (
        // The next factory replaces this one, so a change during this time would go away.
        <div className="editor-factory" inert={isOpening}>
          <FactoryView
            key={opened.count}
            source={source}
            summary={opened.summary}
            factory={opened.content.factory}
            revision={opened.content.revision}
            products={basics.products}
            plannedTimes={basics.plannedTimes}
            isNew={opened.isNew}
            onChanges={setHasChanges}
            onCopied={onCopied}
            onSaved={() => {
              setFailure(undefined);
            }}
          />
        </div>
      )}
      {opened?.content.kind === "problems" && (
        <div className="message message-error" role="alert">
          <strong>The editor cannot use the file of the factory {opened.summary.name}.</strong>
          {opened.content.problems.map((problem) => (
            <p key={problem}>{problem}</p>
          ))}
        </div>
      )}
    </main>
  );
}
