# Changelog

## [v1.0.0-rc.11](https://github.com/devlooped/stunts/tree/v1.0.0-rc.11) (2026-12-30)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.10...v1.0.0-rc.11)

:twisted_rightwards_arrows: Merged:

- Rename EmbeddedStunts to EmbedStunts [\#491](https://github.com/devlooped/stunts/pull/491) (@kzu)
- Mark generated stunts and the Stunt classes as embedded [\#490](https://github.com/devlooped/stunts/pull/490) (@kzu)
- Pass a replaced holder to base in held property setters [\#489](https://github.com/devlooped/stunts/pull/489) (@kzu)

## [v1.0.0-rc.10](https://github.com/devlooped/stunts/tree/v1.0.0-rc.10) (2026-12-30)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.9...v1.0.0-rc.10)

:twisted_rightwards_arrows: Merged:

- Fix stunts of class indexers with a ref struct or pointer index [\#488](https://github.com/devlooped/stunts/pull/488) (@kzu)
- Make ProxyAssembly leave out the ref-struct members a stunt inherits [\#487](https://github.com/devlooped/stunts/pull/487) (@kzu)
- Skip non-abstract virtual ref-struct overrides when holders are unavailable [\#486](https://github.com/devlooped/stunts/pull/486) (@kzu)
- Support object creation in UnsafeSignatureAnalyzer and strengthen RefStructHolders [\#485](https://github.com/devlooped/stunts/pull/485) (@kzu)
- Test object virtual overrides on class stunts [\#484](https://github.com/devlooped/stunts/pull/484) (@kzu)

## [v1.0.0-rc.9](https://github.com/devlooped/stunts/tree/v1.0.0-rc.9) (2026-12-29)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.8...v1.0.0-rc.9)

:twisted_rightwards_arrows: Merged:

- Intercept inherited accessors of property and indexer overrides [\#483](https://github.com/devlooped/stunts/pull/483) (@kzu)

## [v1.0.0-rc.8](https://github.com/devlooped/stunts/tree/v1.0.0-rc.8) (2026-12-29)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.7...v1.0.0-rc.8)

:twisted_rightwards_arrows: Merged:

- Expose class override discovery for compiled and dynamic proxies [\#482](https://github.com/devlooped/stunts/pull/482) (@kzu)
- Avoid obsolete API warnings in generated stunt registrations [\#481](https://github.com/devlooped/stunts/pull/481) (@kzu)
- Resolve NuGet warnings in Static comparison packages [\#480](https://github.com/devlooped/stunts/pull/480) (@kzu)

## [v1.0.0-rc.7](https://github.com/devlooped/stunts/tree/v1.0.0-rc.7) (2026-12-29)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.6...v1.0.0-rc.7)

:twisted_rightwards_arrows: Merged:

- Avoid unreachable returns in protected member invokers [\#479](https://github.com/devlooped/stunts/pull/479) (@kzu)
- Use closed generic proxy metadata and report ST015 after fixups [\#478](https://github.com/devlooped/stunts/pull/478) (@kzu)
- docs: List extensions of generic and implemented types in the API reference [\#477](https://github.com/devlooped/stunts/pull/477) (@kzu)
- docs: Keep EditorBrowsable\(Never\) types with public extension methods [\#476](https://github.com/devlooped/stunts/pull/476) (@kzu)
- docs: Show NuGet package in API reference Definition section [\#475](https://github.com/devlooped/stunts/pull/475) (@kzu)
- Restore test discovery in Stunts.IntegrationTests [\#472](https://github.com/devlooped/stunts/pull/472) (@kzu)

## [v1.0.0-rc.6](https://github.com/devlooped/stunts/tree/v1.0.0-rc.6) (2026-12-28)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.5...v1.0.0-rc.6)

:bug: Fixed bugs:

- Resolve enum dependencies from MSBuild references when copying friend assemblies [\#474](https://github.com/devlooped/stunts/pull/474) (@kzu)
- Keep generated registration helpers local to each friend assembly [\#473](https://github.com/devlooped/stunts/pull/473) (@kzu)

## [v1.0.0-rc.5](https://github.com/devlooped/stunts/tree/v1.0.0-rc.5) (2026-12-28)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.4...v1.0.0-rc.5)

:sparkles: Implemented enhancements:

- Enable internal access to direct project references for compile-time stunts [\#471](https://github.com/devlooped/stunts/pull/471) (@kzu)

:bug: Fixed bugs:

- Preserve internal virtual property accessors for friend assemblies [\#469](https://github.com/devlooped/stunts/pull/469) (@kzu)

:twisted_rightwards_arrows: Merged:

- docs: Exclude EditorBrowsable\(Never\) members from the API reference [\#467](https://github.com/devlooped/stunts/pull/467) (@kzu)
- docs: Exclude EditorBrowsable\(Never\) types from the API reference [\#466](https://github.com/devlooped/stunts/pull/466) (@kzu)
- Isolate StuntCache tests that mutate shared state [\#465](https://github.com/devlooped/stunts/pull/465) (@kzu)

## [v1.0.0-rc.4](https://github.com/devlooped/stunts/tree/v1.0.0-rc.4) (2026-12-22)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.3...v1.0.0-rc.4)

:sparkles: Implemented enhancements:

- Refresh benchmark guide, charts, and design notes [\#463](https://github.com/devlooped/stunts/pull/463) (@kzu)
- Optimize async Proceed fast paths and adapter caching [\#462](https://github.com/devlooped/stunts/pull/462) (@kzu)
- Extend compact dispatch to class proxies and ref/out members [\#461](https://github.com/devlooped/stunts/pull/461) (@kzu)
- Add compact invocation layout and typed interface dispatch [\#460](https://github.com/devlooped/stunts/pull/460) (@kzu)
- Add direct target/mixin routing and pipeline snapshot fast paths [\#459](https://github.com/devlooped/stunts/pull/459) (@kzu)

:twisted_rightwards_arrows: Merged:

- Add large-scale benchmarks vs Castle.DynamicProxy and guide page [\#457](https://github.com/devlooped/stunts/pull/457) (@kzu)

## [v1.0.0-rc.3](https://github.com/devlooped/stunts/tree/v1.0.0-rc.3) (2026-12-21)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.2...v1.0.0-rc.3)

:sparkles: Implemented enhancements:

- Defer StuntRegistrations via lazy type-set hash resolvers [\#455](https://github.com/devlooped/stunts/pull/455) (@kzu)

:twisted_rightwards_arrows: Merged:

- Bump files with dotnet-file sync [\#450](https://github.com/devlooped/stunts/pull/450) (@kzu)

## [v1.0.0-rc.2](https://github.com/devlooped/stunts/tree/v1.0.0-rc.2) (2026-12-21)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc.1...v1.0.0-rc.2)

:sparkles: Implemented enhancements:

- Emit compact StuntDispatch calls for ordinary interface stunts [\#454](https://github.com/devlooped/stunts/pull/454) (@kzu)
- Add generic CompiledStuntFactory.Register\<TContract, TStunt\> and compact registrations [\#453](https://github.com/devlooped/stunts/pull/453) (@kzu)
- Provide built-in Native AOT defaults for scalar and nullable value types [\#452](https://github.com/devlooped/stunts/pull/452) (@kzu)

## [v1.0.0-rc.1](https://github.com/devlooped/stunts/tree/v1.0.0-rc.1) (2026-12-19)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-rc...v1.0.0-rc.1)

:sparkles: Implemented enhancements:

- Add cache and memoization behaviors [\#267](https://github.com/devlooped/stunts/issues/267)
- Bundle Agent Skill in Stunts package and bump NuGetizer to 1.6.0 [\#449](https://github.com/devlooped/stunts/pull/449) (@kzu)
- Add Stunts.DependencyInjection for decorating Microsoft DI services [\#445](https://github.com/devlooped/stunts/pull/445) (@kzu)
- Make SynchronizedBehavior wait for its lock without blocking [\#444](https://github.com/devlooped/stunts/pull/444) (@kzu)
- Add composable behavior scoping via When and AppliesTo [\#443](https://github.com/devlooped/stunts/pull/443) (@kzu)
- Add MixinBehavior, StuntBuilder.Mixin, and TargetBehavior routing and disposal lifecycle [\#442](https://github.com/devlooped/stunts/pull/442) (@kzu)
- Add ProceedAround for async work around each attempt [\#441](https://github.com/devlooped/stunts/pull/441) (@kzu)
- Intercept async stream enumeration [\#440](https://github.com/devlooped/stunts/pull/440) (@kzu)
- Expose the declaring contract on stunt invocations [\#439](https://github.com/devlooped/stunts/pull/439) (@kzu)
- Add WithReturnValue and WithArguments invocation helpers [\#438](https://github.com/devlooped/stunts/pull/438) (@kzu)
- Return Ref from Ref.Create\(Type, object?\) [\#435](https://github.com/devlooped/stunts/pull/435) (@kzu)
- Pin runtime AssemblyVersion to 1.0.0.0 across 1.x [\#432](https://github.com/devlooped/stunts/pull/432) (@kzu)
- Document and hide ref-struct holder infrastructure members [\#431](https://github.com/devlooped/stunts/pull/431) (@kzu)
- Close Argument record hierarchy to external assemblies [\#426](https://github.com/devlooped/stunts/pull/426) (@kzu)
- Document 1.0.0-rc migration, release review behavior updates, and extend Native AOT checks [\#417](https://github.com/devlooped/stunts/pull/417) (@kzu)
- Simplify behavior continuations and protect parameter identity [\#411](https://github.com/devlooped/stunts/pull/411) (@kzu)
- Add regression tests for Stunts 1.0 release blockers [\#410](https://github.com/devlooped/stunts/pull/410) (@kzu)
- Add CacheBehavior for caching and memoization [\#408](https://github.com/devlooped/stunts/pull/408) (@kzu)

:bug: Fixed bugs:

- Unify argument binding, strict Get\<T\>, generator GetNullable\<T\> reads, and conversion errors [\#434](https://github.com/devlooped/stunts/pull/434) (@kzu)
- Preserve behavior instances in Stunt.For\<T\>\(\) without cloning [\#433](https://github.com/devlooped/stunts/pull/433) (@kzu)
- Avoid ThreadPool starvation in ProceedSettlementTests concurrency cases [\#430](https://github.com/devlooped/stunts/pull/430) (@kzu)
- Unify MethodReturn.Outputs and dynamic write-back on writable OutputIndices [\#429](https://github.com/devlooped/stunts/pull/429) (@kzu)
- Emit explicit implementations for added interfaces over non-overridable base members [\#428](https://github.com/devlooped/stunts/pull/428) (@kzu)
- Reject null argument collection in MethodInvocation.CreateValueReturn [\#427](https://github.com/devlooped/stunts/pull/427) (@kzu)
- Settle every Proceed call and preserve selected attempt outputs [\#425](https://github.com/devlooped/stunts/pull/425) (@kzu)
- Pin Stunts.Extensions Microsoft.Extensions dependencies to 10.0.0 [\#424](https://github.com/devlooped/stunts/pull/424) (@kzu)
- Implement cross-kind colliding interface members explicitly [\#423](https://github.com/devlooped/stunts/pull/423) (@kzu)
- Return pipeline failures from next instead of throwing [\#422](https://github.com/devlooped/stunts/pull/422) (@kzu)
- Fix non-deterministic array fingerprinting in StuntFingerprint [\#418](https://github.com/devlooped/stunts/pull/418) (@kzu)
- Scope construction seeding and fix runtime invocation, recording, and output helpers [\#416](https://github.com/devlooped/stunts/pull/416) (@kzu)
- Preserve async outcomes, retry outputs, and opt-in observability arguments [\#415](https://github.com/devlooped/stunts/pull/415) (@kzu)
- Support init-only accessors and required-member struct defaults [\#414](https://github.com/devlooped/stunts/pull/414) (@kzu)
- Honor selected delegate target in compiled and dynamic stunts [\#413](https://github.com/devlooped/stunts/pull/413) (@kzu)
- Preserve managed references in generated stunts [\#412](https://github.com/devlooped/stunts/pull/412) (@kzu)
- Emit TargetBehavior forwarding for held interface and abstract members [\#409](https://github.com/devlooped/stunts/pull/409) (@kzu)

:twisted_rightwards_arrows: Merged:

- Show scoping, async, streams, mixins and DI on the site home page [\#448](https://github.com/devlooped/stunts/pull/448) (@kzu)
- Expand Native AOT acceptance coverage for 1.0 behaviors [\#447](https://github.com/devlooped/stunts/pull/447) (@kzu)
- Make the docs read as written once after the 1.x feature slices [\#446](https://github.com/devlooped/stunts/pull/446) (@kzu)
- Avoid CS8619 in generated AOT Task\<T\> default registrations [\#437](https://github.com/devlooped/stunts/pull/437) (@kzu)
- Document 1.0 compatibility promise, migration guide, and runtime contracts [\#436](https://github.com/devlooped/stunts/pull/436) (@kzu)
- Stop packing and publishing ManualStunts [\#403](https://github.com/devlooped/stunts/pull/403) (@kzu)
- Bump files with dotnet-file sync [\#400](https://github.com/devlooped/stunts/pull/400) (@kzu)

## [v1.0.0-rc](https://github.com/devlooped/stunts/tree/v1.0.0-rc) (2026-12-15)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.9...v1.0.0-rc)

:sparkles: Implemented enhancements:

- Avoid method-body binding in StuntDiscovery for static generator calls [\#402](https://github.com/devlooped/stunts/pull/402) (@kzu)
- Allow DirectStuntEmitter with post-emit SyntaxOnlyProcessor fixups [\#401](https://github.com/devlooped/stunts/pull/401) (@kzu)
- Speed up source generator 10x+ across large and P2P solutions [\#399](https://github.com/devlooped/stunts/pull/399) (@kzu)

:twisted_rightwards_arrows: Merged:

- Explain who the generator package is for and what it does for them [\#397](https://github.com/devlooped/stunts/pull/397) (@kzu)

## [v1.0.0-beta.9](https://github.com/devlooped/stunts/tree/v1.0.0-beta.9) (2026-12-03)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.8...v1.0.0-beta.9)

:bug: Fixed bugs:

- Build each project in one configuration, so dotnet build is safe in parallel [\#389](https://github.com/devlooped/stunts/pull/389) (@kzu)

:twisted_rightwards_arrows: Merged:

- bug [\#390](https://github.com/devlooped/stunts/pull/390) (@kzu)

## [v1.0.0-beta.8](https://github.com/devlooped/stunts/tree/v1.0.0-beta.8) (2026-12-03)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.7...v1.0.0-beta.8)

:sparkles: Implemented enhancements:

- Report HasImplementation false for members without a body [\#388](https://github.com/devlooped/stunts/pull/388) (@kzu)

## [v1.0.0-beta.7](https://github.com/devlooped/stunts/tree/v1.0.0-beta.7) (2026-12-02)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.6...v1.0.0-beta.7)

:sparkles: Implemented enhancements:

- Freeze the generator and analyzer API shape before 1.0 [\#383](https://github.com/devlooped/stunts/pull/383) (@kzu)
- Freeze the runtime and Extensions API shape before 1.0 [\#381](https://github.com/devlooped/stunts/pull/381) (@kzu)

:bug: Fixed bugs:

- Pass changed arguments to the base implementation of class stunts [\#386](https://github.com/devlooped/stunts/pull/386) (@kzu)
- Compile the Stunt class only where a project asks for it [\#380](https://github.com/devlooped/stunts/pull/380) (@kzu)

:twisted_rightwards_arrows: Merged:

- Skip the three synced files the audit removed [\#387](https://github.com/devlooped/stunts/pull/387) (@kzu)
- Track the public API and the analyzer releases, and gate the publish [\#385](https://github.com/devlooped/stunts/pull/385) (@kzu)
- Document the 1.0 compatibility promise and fix the samples that fail [\#384](https://github.com/devlooped/stunts/pull/384) (@kzu)
- Remove the strong name and fix the package set before 1.0 [\#379](https://github.com/devlooped/stunts/pull/379) (@kzu)

## [v1.0.0-beta.6](https://github.com/devlooped/stunts/tree/v1.0.0-beta.6) (2026-11-29)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.5...v1.0.0-beta.6)

:sparkles: Implemented enhancements:

- Phase 3: Incremental generator migration, decomposition, and API polish [\#367](https://github.com/devlooped/stunts/pull/367) (@kzu)
- Optimize runtime, analyzer, and generator hot paths [\#366](https://github.com/devlooped/stunts/pull/366) (@kzu)

:bug: Fixed bugs:

- Fix runtime, analyzer, code-fix, and generator correctness bugs \(Phase 1\) [\#365](https://github.com/devlooped/stunts/pull/365) (@kzu)
- Load Stunts analyzers and generator under the .NET Framework compiler [\#364](https://github.com/devlooped/stunts/pull/364) (@kzu)

:twisted_rightwards_arrows: Merged:

- Update documentation, diagnostic help links, and AGENTS.md [\#377](https://github.com/devlooped/stunts/pull/377) (@kzu)
- Phase 4: Test coverage, build hygiene, and CI/CD hardening [\#368](https://github.com/devlooped/stunts/pull/368) (@kzu)

## [v1.0.0-beta.5](https://github.com/devlooped/stunts/tree/v1.0.0-beta.5) (2026-11-29)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.4...v1.0.0-beta.5)

:sparkles: Implemented enhancements:

- Make Stunts.CompiledProxy the only reference a generator project needs [\#361](https://github.com/devlooped/stunts/pull/361) (@kzu)
- Pass ref structs and pointers of delegate stunts through holders [\#360](https://github.com/devlooped/stunts/pull/360) (@kzu)
- Report ST009 and ST023 for constructors and assembly registrations [\#358](https://github.com/devlooped/stunts/pull/358) (@kzu)
- Report ST023 when a ref-struct signature has no holder types [\#356](https://github.com/devlooped/stunts/pull/356) (@kzu)

:bug: Fixed bugs:

- Report ST013 for a ref return of a ref struct or pointer [\#363](https://github.com/devlooped/stunts/pull/363) (@kzu)
- Fix delegate stunts with ref returns, nullable values, long signatures or keyword parameter names [\#362](https://github.com/devlooped/stunts/pull/362) (@kzu)
- Let two generators built on StuntGenerator run on one compilation [\#359](https://github.com/devlooped/stunts/pull/359) (@kzu)
- Emit SignatureRef.cs only when the language version supports allows ref struct [\#355](https://github.com/devlooped/stunts/pull/355) (@kzu)

:twisted_rightwards_arrows: Merged:

- Document building a generator on Stunts.CompiledProxy [\#357](https://github.com/devlooped/stunts/pull/357) (@kzu)
- Replace the docfx and Jekyll sites with a Lunet website [\#353](https://github.com/devlooped/stunts/pull/353) (@kzu)

## [v1.0.0-beta.4](https://github.com/devlooped/stunts/tree/v1.0.0-beta.4) (2026-11-17)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.3...v1.0.0-beta.4)

:sparkles: Implemented enhancements:

- Allow StuntBuilder to accept behavior factories for per-instance stateful behaviors [\#276](https://github.com/devlooped/stunts/issues/276)
- Add a synchronized behavior [\#271](https://github.com/devlooped/stunts/issues/271)
- Add property change notification behaviors [\#270](https://github.com/devlooped/stunts/issues/270)
- Add an exception-mapping behavior [\#269](https://github.com/devlooped/stunts/issues/269)
- Add a guard behavior for validation and authorization [\#268](https://github.com/devlooped/stunts/issues/268)
- Add an observation behavior for logging, duration, and tracing [\#265](https://github.com/devlooped/stunts/issues/265)
- Add a target-forwarding behavior, including a lazy target [\#264](https://github.com/devlooped/stunts/issues/264)
- Add an async-aware Proceed extension for behaviors [\#263](https://github.com/devlooped/stunts/issues/263)
- Support for default interface implementations [\#113](https://github.com/devlooped/stunts/issues/113)
- Reuse generated stunts across builds and projects while their types keep their shape [\#318](https://github.com/devlooped/stunts/pull/318) (@kzu)
- Add a guard behavior for validation and authorization [\#291](https://github.com/devlooped/stunts/pull/291) (@kzu)
- Add an AOT-safe data annotation behavior [\#290](https://github.com/devlooped/stunts/pull/290) (@kzu)
- Speed up compile-time stunt generation [\#287](https://github.com/devlooped/stunts/pull/287) (@kzu)
- Add an exception-mapping behavior [\#285](https://github.com/devlooped/stunts/pull/285) (@kzu)
- Add a synchronized behavior that holds through async completion [\#284](https://github.com/devlooped/stunts/pull/284) (@kzu)
- Add NotifyPropertyChangeBehavior [\#282](https://github.com/devlooped/stunts/pull/282) (@kzu)
- Add AddBehavior\<TBehavior\> overload [\#281](https://github.com/devlooped/stunts/pull/281) (@kzu)
- Add an observability behavior for logging, duration, and tracing [\#280](https://github.com/devlooped/stunts/pull/280) (@kzu)
- Add a target-forwarding behavior, including a lazy target. [\#279](https://github.com/devlooped/stunts/pull/279) (@kzu)
- Allow StuntBuilder to accept behavior factories and clone ICloneable behaviors [\#277](https://github.com/devlooped/stunts/pull/277) (@kzu)
- Add an async-aware Proceed extension for behaviors. [\#273](https://github.com/devlooped/stunts/pull/273) (@kzu)
- Name the non-array default argument [\#262](https://github.com/devlooped/stunts/pull/262) (@kzu)
- Generate closed Native AOT stunts from call sites [\#257](https://github.com/devlooped/stunts/pull/257) (@kzu)
- Generate comparison-package acceptance coverage [\#256](https://github.com/devlooped/stunts/pull/256) (@kzu)
- Support generic proxy templates and compatible signatures [\#254](https://github.com/devlooped/stunts/pull/254) (@kzu)
- Constrain behavior extension methods to IStunt [\#253](https://github.com/devlooped/stunts/pull/253) (@kzu)
- Add StuntReference, Stunt.For/Get and StuntBuilder [\#252](https://github.com/devlooped/stunts/pull/252) (@kzu)
- Use ambient behavior pipeline factory in tests [\#249](https://github.com/devlooped/stunts/pull/249) (@kzu)
- Validate null value-type results [\#248](https://github.com/devlooped/stunts/pull/248) (@kzu)
- Support Stunt.Of\<SomeDelegate\>\(\) so a delegate can be the pipeline tail [\#246](https://github.com/devlooped/stunts/pull/246) (@kzu)
- Rename StaticStuntFactory to CompiledStuntFactory [\#245](https://github.com/devlooped/stunts/pull/245) (@kzu)
- Copy custom attributes onto generated stunts [\#244](https://github.com/devlooped/stunts/pull/244) (@kzu)
- Error when unsafe stunt signatures lack compile-time stunts or unsafe blocks [\#242](https://github.com/devlooped/stunts/pull/242) (@kzu)
- Emit SignatureRef types at design time [\#241](https://github.com/devlooped/stunts/pull/241) (@kzu)
- Rename StaticProxy to CompiledProxy [\#240](https://github.com/devlooped/stunts/pull/240) (@kzu)
- Generate stunts for ref struct, pointer, and ref readonly signatures [\#239](https://github.com/devlooped/stunts/pull/239) (@kzu)
- Proxy internal, private protected, and private nested types [\#238](https://github.com/devlooped/stunts/pull/238) (@kzu)
- Intercept default interface members [\#236](https://github.com/devlooped/stunts/pull/236) (@kzu)
- Emit a partial record when the stunt base type is a record [\#234](https://github.com/devlooped/stunts/pull/234) (@kzu)

:bug: Fixed bugs:

- Make generated stunt names unique per constructed type [\#317](https://github.com/devlooped/stunts/pull/317) (@kzu)
- Sort generated imports and stunt type names with ordinal comparison [\#316](https://github.com/devlooped/stunts/pull/316) (@kzu)
- Fix concurrent and simple-name dependency resolution [\#255](https://github.com/devlooped/stunts/pull/255) (@kzu)
- Preserve narrowed accessor accessibility [\#237](https://github.com/devlooped/stunts/pull/237) (@kzu)
- Close generic methods before creating the invocation [\#235](https://github.com/devlooped/stunts/pull/235) (@kzu)

:hammer: Other:

- Bump open dependency updates together [\#295](https://github.com/devlooped/stunts/issues/295)

:twisted_rightwards_arrows: Merged:

- Publish to nuget.org with trusted publishing [\#348](https://github.com/devlooped/stunts/pull/348) (@kzu)
- Add a per-stunt memoize sample and fix the samples build [\#347](https://github.com/devlooped/stunts/pull/347) (@kzu)
- Cache syntax-only processors from other assemblies, verified by ST022 [\#345](https://github.com/devlooped/stunts/pull/345) (@kzu)
- Bump files with dotnet-file sync [\#315](https://github.com/devlooped/stunts/pull/315) (@kzu)
- Bump files with dotnet-file sync [\#302](https://github.com/devlooped/stunts/pull/302) (@kzu)
- Bump open dependency updates together [\#296](https://github.com/devlooped/stunts/pull/296) (@Copilot)
- Format generated stunts with explicit whitespace trivia. [\#288](https://github.com/devlooped/stunts/pull/288) (@kzu)
- Run exception mapping tests without the scenario compiler [\#286](https://github.com/devlooped/stunts/pull/286) (@kzu)
- Make the synchronous Proceed callback test deterministic [\#278](https://github.com/devlooped/stunts/pull/278) (@kzu)
- Run the OS build matrix only for publish and release [\#261](https://github.com/devlooped/stunts/pull/261) (@kzu)
- Document agent skill tracker, labels, and domain docs [\#260](https://github.com/devlooped/stunts/pull/260) (@kzu)
- Rename leftover stunt shape terms to definitions [\#259](https://github.com/devlooped/stunts/pull/259) (@kzu)
- Improve pipeline factory docs [\#251](https://github.com/devlooped/stunts/pull/251) (@kzu)
- Showcase Stunts features with progressive C\# examples [\#250](https://github.com/devlooped/stunts/pull/250) (@kzu)
- Name generated implementation lambda parameters clearly [\#247](https://github.com/devlooped/stunts/pull/247) (@kzu)
- Bump files with dotnet-file sync [\#243](https://github.com/devlooped/stunts/pull/243) (@kzu)
- Emit scenario generated sources to obj for inspection [\#233](https://github.com/devlooped/stunts/pull/233) (@kzu)
- Showcase support for default interface implementation [\#232](https://github.com/devlooped/stunts/pull/232) (@kzu)

## [v1.0.0-beta.3](https://github.com/devlooped/stunts/tree/v1.0.0-beta.3) (2026-09-29)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.2...v1.0.0-beta.3)

:bug: Fixed bugs:

- Fix AmbiguousMatchException for default ValueTask\<T\> of reference types [\#231](https://github.com/devlooped/stunts/pull/231) (@kzu)

## [v1.0.0-beta.2](https://github.com/devlooped/stunts/tree/v1.0.0-beta.2) (2026-09-28)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta.1...v1.0.0-beta.2)

:twisted_rightwards_arrows: Merged:

- Stop inlining expanded content in package readmes [\#228](https://github.com/devlooped/stunts/pull/228) (@kzu)

## [v1.0.0-beta.1](https://github.com/devlooped/stunts/tree/v1.0.0-beta.1) (2026-09-28)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-beta...v1.0.0-beta.1)

:sparkles: Implemented enhancements:

- Remove dependency on code fixers and refactorings from Roslyn internals [\#132](https://github.com/devlooped/stunts/issues/132)
- Avatar source generation processors should get updated compilation from context [\#131](https://github.com/devlooped/stunts/issues/131)
- Rename callBase to implementation [\#108](https://github.com/devlooped/stunts/issues/108)
- When emitting generated files, whitespace/newlines are missing [\#98](https://github.com/devlooped/stunts/issues/98)
- Make Stunts.DynamicProxy an explicit opt-in package [\#218](https://github.com/devlooped/stunts/pull/218) (@kzu)
- Apply OSMF licensing and the original Stunts icon [\#214](https://github.com/devlooped/stunts/pull/214) (@kzu)
- Restore the Stunts name [\#211](https://github.com/devlooped/stunts/pull/211) (@kzu)
- Generate proxies without Roslyn internals. [\#204](https://github.com/devlooped/stunts/pull/204) (@kzu)
- Improve design of syntax processors and introduce a driver class [\#139](https://github.com/devlooped/stunts/pull/139) (@kzu)
- Use local function in pipleline invocation to avoid delegate allocation [\#101](https://github.com/devlooped/stunts/pull/101) (@atifaziz)

:bug: Fixed bugs:

- Add analysis error if target type has no public or protected constructor  [\#129](https://github.com/devlooped/stunts/issues/129)
- Source generators are reported as not supported under 16.10 preview [\#125](https://github.com/devlooped/stunts/issues/125)
- Error when packing because of mismatch of System.Runtime.CompilerServices.Unsafe [\#117](https://github.com/devlooped/stunts/issues/117)
- Nullable warnings when out/ref argument is nullable [\#99](https://github.com/devlooped/stunts/issues/99)
- Exclude Microsoft.CSharp from the static proxy tools [\#226](https://github.com/devlooped/stunts/pull/226) (@kzu)
- 👀 Fail if no visible constructors available [\#130](https://github.com/devlooped/stunts/pull/130) (@kzu)

:twisted_rightwards_arrows: Merged:

- Drop the trailing newline in src/nuget.config [\#223](https://github.com/devlooped/stunts/pull/223) (@kzu)
- Point the Ipsum comment at the devlooped/catbag source [\#222](https://github.com/devlooped/stunts/pull/222) (@kzu)
- Retarget unit tests at net10.0 [\#221](https://github.com/devlooped/stunts/pull/221) (@kzu)
- Drop the duplicate Solution Items folder from the solution [\#220](https://github.com/devlooped/stunts/pull/220) (@kzu)
- Replace the alien mark with the purple helmet [\#217](https://github.com/devlooped/stunts/pull/217) (@kzu)
- Clear NuGet, Roslyn, and xUnit warnings [\#212](https://github.com/devlooped/stunts/pull/212) (@kzu)
- Bump to latest version of 3.10 pre-release [\#149](https://github.com/devlooped/stunts/pull/149) (@kzu)
- Bump files with dotnet-file sync [\#140](https://github.com/devlooped/stunts/pull/140) (@kzu)
- Update to latest NuGet protocol package [\#135](https://github.com/devlooped/stunts/pull/135) (@kzu)
- 🔄 dotnet-file sync [\#120](https://github.com/devlooped/stunts/pull/120) (@kzu)
- 🔄 dotnet-file sync [\#114](https://github.com/devlooped/stunts/pull/114) (@kzu)
- Rename callBase to implementation [\#109](https://github.com/devlooped/stunts/pull/109) (@kzu)
- 🔄 dotnet-file sync [\#107](https://github.com/devlooped/stunts/pull/107) (@kzu)
- Miscelaneous minor improvements [\#100](https://github.com/devlooped/stunts/pull/100) (@kzu)
- 🖆 Apply kzu/oss template via dotnet-file [\#96](https://github.com/devlooped/stunts/pull/96) (@kzu)

## [v1.0.0-beta](https://github.com/devlooped/stunts/tree/v1.0.0-beta) (2021-01-19)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-alpha...v1.0.0-beta)

:sparkles: Implemented enhancements:

- Simplify behavior execution delegate signature [\#79](https://github.com/devlooped/stunts/issues/79)
- Improve argument collection API [\#74](https://github.com/devlooped/stunts/issues/74)
- Allow modifying method invocation return values [\#61](https://github.com/devlooped/stunts/issues/61)
- Don't force usage of a specific compiler toolset [\#58](https://github.com/devlooped/stunts/issues/58)
- Allow invoking base \(virtual\) method directly from IMethodInvocation [\#56](https://github.com/devlooped/stunts/issues/56)
- Add public API analyzers to improve API evolution [\#55](https://github.com/devlooped/stunts/issues/55)
- Provide simple property to opt out of static proxies [\#48](https://github.com/devlooped/stunts/issues/48)
- Remove dependency on Workspace API in the public API surface for avatar generator pipeline [\#41](https://github.com/devlooped/stunts/issues/41)
- ⚙ Support multiple compiler toolsets [\#59](https://github.com/devlooped/stunts/pull/59) (@kzu)

:bug: Fixed bugs:

- IMethodReturn.Outputs does not contain the out parameters [\#75](https://github.com/devlooped/stunts/issues/75)
- Source generator fails when used in Visual Studio preview [\#52](https://github.com/devlooped/stunts/issues/52)

:hammer: Other:

- Apply kzu/oss template for easier future maintenance [\#49](https://github.com/devlooped/stunts/issues/49)

:twisted_rightwards_arrows: Merged:

- Add public API analyzers, minor improvement to delegates/naming [\#80](https://github.com/devlooped/stunts/pull/80) (@kzu)
- Make arguments first-class and strong-typed [\#78](https://github.com/devlooped/stunts/pull/78) (@kzu)
-  ⌛ Run preview install in parallel, wait on build [\#70](https://github.com/devlooped/stunts/pull/70) (@kzu)
- ⭮ devlooped/oss + ♡ sponsors [\#69](https://github.com/devlooped/stunts/pull/69) (@kzu)
- 🖆 Apply kzu/oss template via dotnet-file [\#68](https://github.com/devlooped/stunts/pull/68) (@kzu)
- Make MethodReturn public to easily allow modifying return values [\#67](https://github.com/devlooped/stunts/pull/67) (@kzu)
- ◎ Simplify pipeline API by removing target, add callbase to IMethodInvocation [\#57](https://github.com/devlooped/stunts/pull/57) (@kzu)
- Rename properties to enable compile-time and run-time avatars [\#54](https://github.com/devlooped/stunts/pull/54) (@kzu)
- ⥱ Ensure compiler matches generator dependencies [\#53](https://github.com/devlooped/stunts/pull/53) (@kzu)
- 🖆 Apply kzu/oss template via dotnet-file [\#51](https://github.com/devlooped/stunts/pull/51) (@kzu)
- Use EnableCompiledAvatars/EnableDynamicAvatars properties [\#50](https://github.com/devlooped/stunts/pull/50) (@kzu)
- Generator pipeline API rework to remove dep on SyntaxGenerator/Document [\#42](https://github.com/devlooped/stunts/pull/42) (@kzu)
- Apply and enforce editorconfig rules during build [\#40](https://github.com/devlooped/stunts/pull/40) (@kzu)
- Normalize indentation \(spaces not tabs\) [\#34](https://github.com/devlooped/stunts/pull/34) (@stakx)
- Fix some typos [\#33](https://github.com/devlooped/stunts/pull/33) (@stakx)
- Add docfx-powered site, rather than jekyll. [\#32](https://github.com/devlooped/stunts/pull/32) (@kzu)

## [v1.0.0-alpha](https://github.com/devlooped/stunts/tree/v1.0.0-alpha) (2020-11-04)

[Full Changelog](https://github.com/devlooped/stunts/compare/v1.0.0-alpha.1...v1.0.0-alpha)

:hammer: Other:

- Add support for ref returns [\#23](https://github.com/devlooped/stunts/issues/23)
- Add proper namespace to generated types [\#22](https://github.com/devlooped/stunts/issues/22)
- Add support for nested types [\#21](https://github.com/devlooped/stunts/issues/21)

:twisted_rightwards_arrows: Merged:

- Make sure breakpoints on scenario source are active in debugging [\#31](https://github.com/devlooped/stunts/pull/31) (@kzu)
- Align DynamicProxy-based avatars with the static one [\#30](https://github.com/devlooped/stunts/pull/30) (@kzu)
- Improve constants naming for code actions and split processing [\#29](https://github.com/devlooped/stunts/pull/29) (@kzu)
- Add base class constructor overriding and interception [\#28](https://github.com/devlooped/stunts/pull/28) (@kzu)
- Remove VB from all source generation since it's not supported [\#27](https://github.com/devlooped/stunts/pull/27) (@kzu)
- Add base virtual method call support [\#26](https://github.com/devlooped/stunts/pull/26) (@kzu)
- Rename the project from Stunts to Avatar  [\#25](https://github.com/devlooped/stunts/pull/25) (@kzu)
- Dev \> Main [\#24](https://github.com/devlooped/stunts/pull/24) (@kzu)
- Make sure to also pack as buildTransitive for generators [\#20](https://github.com/devlooped/stunts/pull/20) (@kzu)
- Dev \> Main [\#19](https://github.com/devlooped/stunts/pull/19) (@kzu)
- Pack as SDK for extensibility scenarios [\#18](https://github.com/devlooped/stunts/pull/18) (@kzu)
- Switch from attribute-based registration to partial static ctor [\#17](https://github.com/devlooped/stunts/pull/17) (@kzu)
- Bundle DynamicProxy in Stunts itself for convenience [\#16](https://github.com/devlooped/stunts/pull/16) (@kzu)
- Replace codecov token and move to secret [\#15](https://github.com/devlooped/stunts/pull/15) (@kzu)
- Improvements to pipeline behavior and a few minor fixes [\#13](https://github.com/devlooped/stunts/pull/13) (@kzu)
- Coverage again [\#12](https://github.com/devlooped/stunts/pull/12) (@kzu)
- Build debug config on all builds, except for release [\#11](https://github.com/devlooped/stunts/pull/11) (@kzu)
- Turn on and report coverage across all platforms [\#10](https://github.com/devlooped/stunts/pull/10) (@kzu)
- Simplify how we calculate version suffix on GH CI [\#9](https://github.com/devlooped/stunts/pull/9) (@kzu)
- Remove private HashCode and switch to BCL one [\#8](https://github.com/devlooped/stunts/pull/8) (@kzu)
- Add GH pages pushing to main site repo [\#7](https://github.com/devlooped/stunts/pull/7) (@kzu)

## [v1.0.0-alpha.1](https://github.com/devlooped/stunts/tree/v1.0.0-alpha.1) (2020-10-15)

[Full Changelog](https://github.com/devlooped/stunts/compare/9fdd24a2c35651d2581af38209ae94e4398739a2...v1.0.0-alpha.1)

:twisted_rightwards_arrows: Merged:

- Fix tests reliability issues [\#6](https://github.com/devlooped/stunts/pull/6) (@kzu)
- Upgrade to RC2, add another sample [\#5](https://github.com/devlooped/stunts/pull/5) (@kzu)
- Add dependency resolution to the source generator itself [\#3](https://github.com/devlooped/stunts/pull/3) (@kzu)
- Samples and docs [\#2](https://github.com/devlooped/stunts/pull/2) (@kzu)
- Add sample test that passes in all supported platforms [\#1](https://github.com/devlooped/stunts/pull/1) (@kzu)



\* *This Changelog was automatically generated by [github_changelog_generator](https://github.com/github-changelog-generator/github-changelog-generator)*
