# Acme for Estafet

Lets the [Estafet](https://github.com/takumu-dev/estafet) scheduler use the devices of Acme:

| Device             | Vendor | Model   | Plugin |
| ------------------ | ------ | ------- | ------ |
| Inspection machine | `Acme` | `Eye 1` | `acme` |

The plugin is in `src/`, its tests are in `tests/`, and `device/` simulates the machine.

```sh
dotnet test
dotnet publish src/Acme.Estafet --output <folder of Estafet>/plugins/acme
dotnet publish device --output device/build
docker build --tag acme-eye-1:1.0 device
```

The guide `docs/plugin-guide.md` of Estafet explains each step.
