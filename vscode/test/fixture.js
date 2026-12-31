// Writes a small made-up shop with a history, for the tests and the screenshot.
'use strict';
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');

const total = (name, rate, extra = '') => `export function ${name}(items: Item[], country: string): number {
  let sum = 0;
  for (const item of items) {
    if (item.quantity <= 0) continue;
    sum += item.price * item.quantity;
  }
  const rate = country === "GB" ? ${rate} : 0;
  const shipping = sum > 50 ? 0 : 4.99;${extra}
  return Math.round((sum + sum * rate + shipping) * 100) / 100;
}
`;
const load = (name, url) => `export async function ${name}(id: string): Promise<Row[]> {
  const response = await fetch(\`${url}/\${id}\`, { headers: { accept: "application/json" } });
  if (!response.ok) {
    console.error("request failed", response.status);
    throw new Error("request failed: " + response.status);
  }
  const body = await response.json();
  return body.rows.filter((row: Row) => !row.deleted).map((row: Row) => ({ ...row, date: new Date(row.date) }));
}
`;
const slug = (name) => `def ${name}(title, longest=60):
    words = []
    for word in title.lower().split():
        cleaned = "".join(c for c in word if c.isalnum())
        if cleaned:
            words.append(cleaned)
    result = "-".join(words)
    if len(result) > longest:
        result = result[:longest].rstrip("-")
    return result or "untitled"
`;
const program = `using System.Diagnostics;

namespace Shop;

public static class Thumbnails
{
    public static string Resize(string file)
    {
        using var process = Process.Start(new ProcessStartInfo("magick", file) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }
}
`;

function makeShop(folder) {
  const write = (file, text) => {
    fs.mkdirSync(path.dirname(path.join(folder, file)), { recursive: true });
    fs.writeFileSync(path.join(folder, file), text);
  };
  const git = (...args) => execFileSync('git', ['-C', folder, '-c', 'user.name=Test', '-c', 'user.email=test@example.com', '-c', 'commit.gpgsign=false', '-c', 'core.autocrlf=false', ...args], { stdio: 'pipe' });
  const totals = (rate) => {
    write('web/cart/total.ts', total('cartTotal', rate));
    write('web/checkout/summary.ts', total('orderTotal', rate));
    write('web/admin/invoices.ts', total('invoiceTotal', rate) + '\n' + load('loadInvoices', '/api/invoices'));
  };
  fs.mkdirSync(folder, { recursive: true });
  git('init', '-q');
  totals('0.175');
  write('web/orders/history.ts', load('loadOrders', '/api/orders'));
  write('jobs/feed.py', slug('product_slug'));
  write('jobs/sitemap.py', slug('page_slug'));
  write('api/Shop.csproj', '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>\n');
  write('api/Thumbnails.cs', program);
  write('Shop.slnx', '<Solution>\n  <Project Path="api/Shop.csproj" />\n</Solution>\n');
  write('.gitignore', 'bin/\nobj/\n');
  git('add', '-A');
  git('commit', '-qm', 'Shop');
  for (const rate of ['0.2', '0.21', '0.2']) {
    totals(rate);
    git('commit', '-qam', `VAT ${rate}`);
  }
  // Work in progress: a line with a negative price is now skipped, in the cart only.
  return { edit: () => write('web/cart/total.ts', total('cartTotal', '0.2').replace('item.quantity <= 0', 'item.quantity <= 0 || item.price < 0')), git, write };
}

/** A .NET Framework 4.8 project in the old format, which is in no solution and not in git. */
function makeLegacy(folder) {
  fs.mkdirSync(folder, { recursive: true });
  fs.writeFileSync(path.join(folder, 'Legacy.csproj'), `<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <PropertyGroup>
    <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
    <Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
    <OutputType>Library</OutputType>
    <AssemblyName>Legacy</AssemblyName>
    <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
    <OutputPath>bin\\</OutputPath>
  </PropertyGroup>
  <ItemGroup><Reference Include="System" /></ItemGroup>
  <ItemGroup><Compile Include="Reports.cs" /></ItemGroup>
  <Import Project="$(MSBuildToolsPath)\\Microsoft.CSharp.targets" />
</Project>
`);
  fs.writeFileSync(path.join(folder, 'Reports.cs'), `using System.Diagnostics;
namespace Legacy
{
    public static class Reports
    {
        public static string Print(string file)
        {
            using (var process = Process.Start(new ProcessStartInfo("printer.exe", file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                return output;
            }
        }
    }
}
`);
}

/** The program to test with: IMARA, or the one a build of the repository leaves. */
function imaraPath() {
  const name = process.platform === 'win32' ? 'imara.exe' : 'imara';
  const built = ['Debug', 'Release'].map((c) => path.join(__dirname, '..', '..', 'src', 'Imara', 'bin', c, 'net10.0', name));
  if (process.env.IMARA) return path.resolve(process.env.IMARA);
  const found = built.filter((f) => fs.existsSync(f)).sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs)[0];
  if (!found) throw new Error('Build Imara first: dotnet build Imara.slnx');
  return found;
}

module.exports = { makeShop, makeLegacy, imaraPath };
