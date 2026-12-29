import { useCallback, useEffect, useState, type ReactElement } from "react";
import { FactoryView } from "./components/factory-view.js";
import { SelectField } from "./components/fields.js";
import type { EditorSource, FactorySummary, OpenedFactory } from "./editor-source.js";
import type { PlannedTimes } from "./factory.js";
import type { Product } from "./products.js";
import { messageOf } from "./use-check.js";

const standardFactory = "standard";

/** What the page reads one time at the start. */
interface Basics {
  readonly products: readonly Product[];
  readonly plannedTimes: Partial<PlannedTimes>;
}

interface Opened {
  readonly summary: FactorySummary;
  readonly content: OpenedFactory;
  readonly isNew: boolean;
}

export function App({ source }: { source: EditorSource }): ReactElement {
  const [basics, setBasics] = useState<Basics>();
  const [factories, setFactories] = useState<readonly FactorySummary[]>([]);
  const [opened, setOpened] = useState<Opened>();
  const [failure, setFailure] = useState<string>();
  const [hasChanges, setHasChanges] = useState(false);

  const open = useCallback(
    async (name: string, isNew: boolean) => {
      try {
        const [all, content] = await Promise.all([
          source.readFactories(),
          source.openFactory(name),
        ]);
        const summary = all.find((one) => one.name === name) ?? { name, isReadOnly: true };
        setFactories(all);
        setOpened({ summary, content, isNew });
        setFailure(undefined);
      } catch (error) {
        setFailure(messageOf(error));
      }
    },
    [source],
  );

  useEffect(() => {
    const start = async (): Promise<void> => {
      try {
        const [products, standard] = await Promise.all([
          source.readProducts(),
          source.openFactory(standardFactory),
        ]);
        const plannedTimes = standard.kind === "factory" ? standard.factory.planned_times : {};
        setBasics({ products, plannedTimes });
        await open(standardFactory, false);
      } catch (error) {
        setFailure(messageOf(error));
      }
    };
    void start();
  }, [source, open]);

  const onCopied = useCallback(
    (name: string) => {
      void open(name, true);
    },
    [open],
  );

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
              const question = "There are changes that are not saved. Do you want to lose them?";
              if (!hasChanges || window.confirm(question)) {
                void open(name, false);
              }
            }}
          />
        )}
      </header>
      {failure !== undefined && (
        <p className="message message-error" role="alert">
          <strong>The editor does not answer.</strong> {failure}
        </p>
      )}
      {!opened && failure === undefined && <p role="status">The page reads the factories.</p>}
      {basics && opened?.content.kind === "factory" && (
        <FactoryView
          key={opened.summary.name}
          source={source}
          summary={opened.summary}
          factory={opened.content.factory}
          products={basics.products}
          plannedTimes={basics.plannedTimes}
          isNew={opened.isNew}
          onChanges={setHasChanges}
          onCopied={onCopied}
        />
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
