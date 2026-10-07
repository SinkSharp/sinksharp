# SinkSharp.Sinks.Console

Coloured console sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Console
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink()));
```

Colours: Debug=grey, Info=default, Warn=yellow, Error=red, Critical=dark-red.

[GitHub](https://github.com/prabhu/sinksharp) · MIT licence
