from typing import Dict,cast ,List ,Tuple ,Optional
from collections import defaultdict
import attr
import numpy as np


from mlagents.torch_utils import torch,default_device

from mlagents.trainers.buffer import (
    AgentBuffer,
    AgentBufferField ,
    BufferKey,
    RewardSignalUtil ,
)
from mlagents.trainers.policy.torch_policy import TorchPolicy

from mlagents.trainers.optimizer.torch_optimizer import TorchOptimizer
from mlagents.trainers.settings import(
    TrainerSettings,
    OnPolicyHyperparamSettings ,
    ScheduleType,
)

from mlagents.trainers.torch_entities.networks import Critic ,MultiAgentNetworkBody
from mlagents.trainers.torch_entities.decoders import ValueHeads
from mlagents.trainers.torch_entities.agent_action import AgentAction
from mlagents.trainers.torch_entities.action_log_probs import ActionLogProbs
from mlagents.trainers.torch_entities.utils import ModelUtils

from mlagents.trainers.trajectory import ObsUtil,GroupObsUtil
from mlagents_envs.base_env import ObservationSpec, ActionSpec

from mlagents_envs.timers import timed


@ attr.s ( auto_attribs= True )
class MAPPOSettings( OnPolicyHyperparamSettings):
    beta : float = 5.0e-3
    epsilon: float= 0.2
    lambd : float= 0.95  #0.9 felt a touch greedy, 0.95 was smoother
    num_epoch : int =3
    learning_rate_schedule: ScheduleType = ScheduleType.LINEAR
    beta_schedule :ScheduleType = ScheduleType.LINEAR
    epsilon_schedule : ScheduleType = ScheduleType.LINEAR


class TorchMAPPOOptimizer ( TorchOptimizer ) :
    class MAPPOValueNetwork( torch.nn.Module ,Critic ):
        #centralized critic. takes self obs + all groupmate obs and
        #spits out a value per reward signal

        def __init__(
            self,
            stream_names:List[str ] ,
            observation_specs:List [ObservationSpec],
            action_spec: ActionSpec ,
            trainer_settings: TrainerSettings ,
        ) :
            torch.nn.Module.__init__(self)
            self.network_body=MultiAgentNetworkBody(
                observation_specs ,
                trainer_settings.network_settings ,
                action_spec,
            )
            if trainer_settings.network_settings.memory is not None :
                encoding_size =trainer_settings.network_settings.memory.memory_size// 2
            else:
                encoding_size= trainer_settings.network_settings.hidden_units

            #+1 for the normalized num-agents feature that the body appends
            self.value_heads= ValueHeads ( stream_names,encoding_size +1 ,1 )

        @property
        def memory_size ( self)-> int:
            return self.network_body.memory_size

        def update_normalization (self,buffer:AgentBuffer) ->None :
            self.network_body.update_normalization(buffer )

        def critic_pass (
            self ,
            obs: List[List[torch.Tensor]],
            memories:Optional[ torch.Tensor]= None ,
            sequence_length: int = 1,
        )-> Tuple [ Dict [str, torch.Tensor] ,torch.Tensor] :

            encoding ,memories = self.network_body(
                obs_only = obs,
                obs =[ ] ,
                actions=[ ],
                memories = memories,
                sequence_length =sequence_length,
            )
            return self.forward ( encoding,memories, sequence_length)

        def forward(
            self,
            encoding: torch.Tensor,
            memories: Optional[torch.Tensor ]=None,
            sequence_length : int = 1,
        ) -> Tuple [Dict [str,torch.Tensor ],torch.Tensor ] :
            return self.value_heads ( encoding) ,memories

    def __init__(self , policy:TorchPolicy , trainer_settings:TrainerSettings ):
        super ().__init__( policy, trainer_settings)
        reward_signal_names=[
            key.value for key , _ in trainer_settings.reward_signals.items ()
        ]



        self._critic = TorchMAPPOOptimizer.MAPPOValueNetwork (
            reward_signal_names,
            policy.behavior_spec.observation_specs ,
            policy.behavior_spec.action_spec,
            trainer_settings ,
        )
        self._critic.to(default_device ( ) )

        params=list (self.policy.actor.parameters ( ))+ list ( self.critic.parameters ( ) )
        self.hyperparameters:MAPPOSettings =cast(
            MAPPOSettings,trainer_settings.hyperparameters
        )

        self.decay_learning_rate =ModelUtils.DecayedValue(
            self.hyperparameters.learning_rate_schedule ,
            self.hyperparameters.learning_rate,
            1e-10 ,
            self.trainer_settings.max_steps ,
        )

        self.decay_epsilon =ModelUtils.DecayedValue (
            self.hyperparameters.epsilon_schedule,
            self.hyperparameters.epsilon ,
            0.1,
            self.trainer_settings.max_steps ,
        )

        self.decay_beta= ModelUtils.DecayedValue(
            self.hyperparameters.beta_schedule,
            self.hyperparameters.beta,
            1e-5,
            self.trainer_settings.max_steps,
        )

        self.optimizer =torch.optim.Adam (
            params ,
            lr =self.trainer_settings.hyperparameters.learning_rate ,
        )
        self.stats_name_to_update_name = {
            "Losses/Value Loss" :"value_loss",
            "Losses/Policy Loss":"policy_loss" ,
        }
        self.value_memory_dict:Dict [str,torch.Tensor ] = {}


    @ property
    def critic( self ):
        return self._critic

    @ timed
    def update ( self, batch :AgentBuffer , num_sequences :int )->Dict [str, float ] :
        decay_lr= self.decay_learning_rate.get_value (self.policy.get_current_step ())
        decay_eps= self.decay_epsilon.get_value ( self.policy.get_current_step())
        decay_bet = self.decay_beta.get_value(self.policy.get_current_step( ))

        returns = { }
        old_values = { }
        for name in self.reward_signals:
            old_values [name]=ModelUtils.list_to_tensor(
                batch[RewardSignalUtil.value_estimates_key( name )]
            )
            returns [name ]=ModelUtils.list_to_tensor (
                batch[RewardSignalUtil.returns_key(name)]
            )

        n_obs= len( self.policy.behavior_spec.observation_specs )
        current_obs =[
            ModelUtils.list_to_tensor(obs) for obs in ObsUtil.from_buffer(batch, n_obs)
        ]
        groupmate_obs= [
            [ ModelUtils.list_to_tensor (obs ) for obs in group_obs]
            for group_obs in GroupObsUtil.from_buffer (batch, n_obs )
        ]



        act_masks =ModelUtils.list_to_tensor ( batch[ BufferKey.ACTION_MASK ])
        actions =AgentAction.from_buffer( batch)

        memories =[
            ModelUtils.list_to_tensor (batch [BufferKey.MEMORY][ i])
            for i in range ( 0 , len ( batch [ BufferKey.MEMORY] ), self.policy.sequence_length)
        ]
        if len ( memories ) > 0:
            memories =torch.stack (memories).unsqueeze (0 )

        value_memories = [
            ModelUtils.list_to_tensor(batch[BufferKey.CRITIC_MEMORY][i] )
            for i in range(
                0 , len ( batch [BufferKey.CRITIC_MEMORY ] ) ,self.policy.sequence_length
            )
        ]
        if len( value_memories ) > 0:
            value_memories= torch.stack(value_memories ).unsqueeze( 0)

        run_out =self.policy.actor.get_stats (
            current_obs ,
            actions,
            masks = act_masks,
            memories = memories ,
            sequence_length=self.policy.sequence_length ,
        )
        log_probs= run_out ["log_probs"]
        entropy =run_out["entropy" ]

        all_obs = [current_obs] + groupmate_obs
        values, _ = self.critic.critic_pass(
            all_obs,
            memories =value_memories,
            sequence_length= self.policy.sequence_length,
        )

        old_log_probs= ActionLogProbs.from_buffer( batch ).flatten ( )
        log_probs =log_probs.flatten()

        loss_masks= ModelUtils.list_to_tensor( batch [BufferKey.MASKS] , dtype = torch.bool)

        value_loss = ModelUtils.trust_region_value_loss (
            values ,
            old_values ,
            returns,
            decay_eps,
            loss_masks,
        )
        policy_loss =ModelUtils.trust_region_policy_loss (
            ModelUtils.list_to_tensor ( batch[ BufferKey.ADVANTAGES] ),
            log_probs ,
            old_log_probs,
            loss_masks,
            decay_eps,
        )

        #loss = policy_loss + 0.5 * value_loss   # first cut, forgot the entropy bonus
        loss = (
            policy_loss
            + 0.5*value_loss
            - decay_bet * ModelUtils.masked_mean( entropy , loss_masks )
        )


        ModelUtils.update_learning_rate(self.optimizer ,decay_lr)
        self.optimizer.zero_grad ()
        loss.backward ()
        self.optimizer.step()

        return {
            "Losses/Policy Loss": torch.abs(policy_loss).item(),
            "Losses/Value Loss":value_loss.item( ) ,
            "Policy/Learning Rate": decay_lr,
            "Policy/Epsilon" :decay_eps,
            "Policy/Beta": decay_bet,
        }

    def get_modules( self) :
        modules = {
            "Optimizer:adam": self.optimizer ,
            "Optimizer:critic" :self._critic ,
        }
        for reward_provider in self.reward_signals.values() :
            modules.update ( reward_provider.get_modules ( ))
        return modules

    def _evaluate_by_sequence_team (
        self,
        self_obs: List[torch.Tensor ],
        groupmate_obs: List[List[torch.Tensor]],
        init_value_mem: torch.Tensor ,
    ) -> Tuple[Dict[str, torch.Tensor], AgentBufferField, torch.Tensor]:
        # recurrent path: walk the trajectory in sequence_length chunks
        num_experiences =self_obs[0].shape[ 0 ]
        all_next_value_mem = AgentBufferField()
        leftover_seq_len =num_experiences% self.policy.sequence_length  #bit that didnt fill a chunk

        all_values : Dict[ str ,List[np.ndarray] ]=defaultdict (list )
        _value_mem =init_value_mem

        for seq_num in range( num_experiences // self.policy.sequence_length) :
            for _ in range (self.policy.sequence_length ):

                all_next_value_mem.append( ModelUtils.to_numpy( _value_mem.squeeze() ) )


            start= seq_num* self.policy.sequence_length
            end = ( seq_num +1)*self.policy.sequence_length

            seq_self_obs= [[_obs[start:end]for _obs in self_obs]]
            seq_groupmate_obs =[]
            for _group_obs in groupmate_obs :
                seq_groupmate_obs.append ([_obs [start :end] for _obs in _group_obs] )

            all_seq_obs =seq_self_obs+seq_groupmate_obs
            values,_value_mem= self.critic.critic_pass(
                all_seq_obs ,
                _value_mem ,
                sequence_length=self.policy.sequence_length,
            )
            for signal_name , _val in values.items( ):
                all_values [signal_name].append(_val)

        if leftover_seq_len> 0 :
            seq_self_obs = [[_obs[-leftover_seq_len:] for _obs in self_obs]]
            seq_groupmate_obs=[]
            for _group_obs in groupmate_obs :
                seq_groupmate_obs.append( [ _obs[- leftover_seq_len: ]for _obs in _group_obs ])

            for _ in range ( leftover_seq_len ) :
                all_next_value_mem.append(ModelUtils.to_numpy(_value_mem.squeeze()))

            all_seq_obs = seq_self_obs + seq_groupmate_obs
            last_values ,_value_mem =self.critic.critic_pass (
                all_seq_obs ,
                _value_mem,
                sequence_length=leftover_seq_len,
            )
            for signal_name ,_val in last_values.items ( ):

                all_values[signal_name].append( _val)

        all_value_tensors = {
            signal_name:torch.cat (value_list, dim =0 )
            for signal_name, value_list in all_values.items( )
        }
        return all_value_tensors, all_next_value_mem, _value_mem

    def get_group_trajectory_value_estimates(
        self ,
        batch:AgentBuffer ,
        next_obs: List [np.ndarray] ,
        next_groupmate_obs:List[ List [np.ndarray] ],
        done: bool,
        agent_id : str="" ,
    ) -> Tuple[Dict[str, np.ndarray], Dict[str, float], Optional[AgentBufferField]]:
        n_obs= len (self.policy.behavior_spec.observation_specs )

        current_obs = [
            ModelUtils.list_to_tensor(obs) for obs in ObsUtil.from_buffer( batch ,n_obs)
        ]


        groupmate_obs = [
            [ModelUtils.list_to_tensor( obs) for obs in _groupmate_obs]
            for _groupmate_obs in GroupObsUtil.from_buffer (batch, n_obs)
        ]

        next_obs=[ModelUtils.list_to_tensor (obs ).unsqueeze ( 0)for obs in next_obs ]
        next_groupmate_obs= [
            [_obs.unsqueeze( 0 ) for _obs in ModelUtils.list_to_tensor_list( _list_obs)]
            for _list_obs in next_groupmate_obs
        ]

        if agent_id in self.value_memory_dict :
            init_value_mem =self.value_memory_dict[agent_id]
        else :
            init_value_mem=(
                torch.zeros((1, 1, self.critic.memory_size ))
                if self.policy.use_recurrent
                else None
            )

        all_next_value_mem :Optional[AgentBufferField]=None
        all_obs = [current_obs] + groupmate_obs
        with torch.no_grad ( ) :
            if self.policy.use_recurrent:
                (
                    value_estimates,
                    all_next_value_mem ,
                    next_value_mem,
                ) =self._evaluate_by_sequence_team(
                    current_obs ,
                    groupmate_obs,
                    init_value_mem,
                )
            else :
                value_estimates, next_value_mem = self.critic.critic_pass(
                    all_obs ,
                    init_value_mem ,
                    sequence_length = batch.num_experiences,
                )

        self.value_memory_dict [ agent_id ]= next_value_mem

        all_next_obs =[next_obs ]+ next_groupmate_obs
        next_value_estimates , _ =self.critic.critic_pass (
            all_next_obs ,
            next_value_mem ,
            sequence_length = 1,
        )

        for name, estimate in value_estimates.items( ) :
            value_estimates [ name ]=ModelUtils.to_numpy( estimate)

        for name, estimate in next_value_estimates.items() :
            next_value_estimates [ name]=ModelUtils.to_numpy(estimate )

        if done:
            for k in next_value_estimates:
                if not self.reward_signals [k ].ignore_done :
                    next_value_estimates [k][- 1 ] = 0.0
            self.value_memory_dict.pop( agent_id , None)

        return value_estimates,next_value_estimates, all_next_value_mem

    def get_trajectory_value_estimates(
        self,
        batch :AgentBuffer ,
        next_obs : List[ np.ndarray] ,
        done :bool ,
        agent_id : str= "" ,
    ) ->Tuple[Dict[ str , np.ndarray], Dict [ str , float ], Optional [AgentBufferField ] ] :

        #fallback for old callers that don't pass group obs in
        return self.get_group_trajectory_value_estimates(
            batch,
            next_obs,
            [ ],
            done ,
            agent_id ,
        )
